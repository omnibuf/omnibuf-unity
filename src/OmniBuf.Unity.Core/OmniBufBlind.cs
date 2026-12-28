using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace OmniBuf;

/// <summary>
/// Schema-less decoder and deterministic zero-dependency RFC 8259 JSON serializer for arbitrary OmniBuf packets.
/// </summary>
public static class OmniBufBlind
{
    private sealed class BlindSchema
    {
        public SchemaMeta? Local { get; set; }
        public BlindSchema? Parent { get; set; }

        public string FieldName(uint fieldNum)
        {
            for (BlindSchema? s = this; s is not null; s = s.Parent)
            {
                if (s.Local is not null && s.Local.Fields.TryGetValue(fieldNum, out string? name))
                {
                    return string.IsNullOrEmpty(name) ? $"field_{fieldNum}" : name;
                }
            }

            return $"field_{fieldNum}";
        }

        public BlindSchema? Child(uint fieldNum)
        {
            BlindSchema? parentChild = Parent?.Child(fieldNum);
            SchemaMeta? localChild = null;
            Local?.Children.TryGetValue(fieldNum, out localChild);
            if (parentChild is null && localChild is null)
            {
                return null;
            }

            return localChild is not null
                ? new BlindSchema { Local = localChild, Parent = parentChild }
                : parentChild;
        }
    }

    private struct SubMsgAccum
    {
        public int FirstOffset;
        public int FirstLength;
        public byte[]? Merged;
        public int MergedLen;
    }

    private sealed class ContainerShape
    {
        public ContainerShape(
            OmniBufWireType kind,
            OmniBufWireType keyOrElem,
            OmniBufWireType val,
            ContainerShape? inner)
        {
            Kind = kind;
            KeyOrElem = keyOrElem;
            Val = val;
            Inner = inner;
        }

        public OmniBufWireType Kind { get; }
        public OmniBufWireType KeyOrElem { get; }
        public OmniBufWireType Val { get; }
        public ContainerShape? Inner { get; }
    }

    /// <summary>
    /// Decodes an arbitrary OmniBuf packet into a nested dictionary using wire tags and any embedded Field #0 metadata.
    /// </summary>
    public static Dictionary<string, object?> DecodeBlind(
        ReadOnlySpan<byte> packet,
        int maxDepth = OmniBufConstants.MaxNestingDepth) =>
        DecodeBlind(packet, new UnmarshalOptions(maxNestingDepth: maxDepth));

    public static Dictionary<string, object?> DecodeBlind(
        ReadOnlySpan<byte> packet,
        UnmarshalOptions options)
    {
        options.ValidateMessageLength(packet.Length);
        return DecodeMessage(packet, schema: null, depth: 0, options: options);
    }

    /// <summary>
    /// Decodes an arbitrary OmniBuf packet and formats it as canonical RFC 8259 JSON without external dependencies.
    /// When <paramref name="fallbackOnNonFinite"/> is true (used by TIER_BLIND conformance), "{}" is returned if the packet
    /// contains NaN or Infinity floats; otherwise an <see cref="OmniBufException"/> is thrown.
    /// </summary>
    public static string DecodeBlindJson(
        ReadOnlySpan<byte> packet,
        bool fallbackOnNonFinite = false,
        int maxDepth = OmniBufConstants.MaxNestingDepth) =>
        DecodeBlindJson(packet, new UnmarshalOptions(maxNestingDepth: maxDepth), fallbackOnNonFinite);

    public static string DecodeBlindJson(
        ReadOnlySpan<byte> packet,
        UnmarshalOptions options,
        bool fallbackOnNonFinite = false)
    {
        Dictionary<string, object?> decoded = DecodeBlind(packet, options);
        if (ContainsNonFiniteFloat(decoded))
        {
            if (fallbackOnNonFinite)
            {
                return "{}";
            }

            throw new OmniBufException("omnibuf: cannot format NaN or Infinity as strict JSON");
        }

        var sb = new StringBuilder(256);
        WriteJsonValue(sb, decoded);
        return sb.ToString();
    }

    private static Dictionary<string, object?> DecodeMessage(
        ReadOnlySpan<byte> data,
        BlindSchema? schema,
        int depth,
        UnmarshalOptions options)
    {
        int maxDepth = options.MaxNestingDepth;
        if (depth > maxDepth)
        {
            throw new OmniBufException($"omnibuf: blind decode depth {depth} exceeds maximum {maxDepth}");
        }

        // Pass 1: Pre-scan all Field #0 (SchemaMeta) blocks so trailing metadata resolves earlier fields.
        SchemaMeta? localMeta = null;
        int scanPos = 0;
        while (scanPos < data.Length)
        {
            (uint fnum, OmniBufWireType wt) = OmniBufDecoder.ReadTag(data, ref scanPos);
            if (fnum == 0)
            {
                ReadOnlySpan<byte> metaBody = OmniBufDecoder.ReadLenSlice(data, ref scanPos, 0);
                SchemaMeta decodedMeta = SchemaMeta.Decode(metaBody, options, depth + 1);
                localMeta = SchemaMeta.Merge(localMeta, decodedMeta);
            }
            else if (!OmniBufDecoder.TryFastSkipValue(data, ref scanPos, wt))
            {
                throw new OmniBufException($"omnibuf: truncated or invalid field #{fnum} at {scanPos}");
            }
        }

        BlindSchema? activeSchema = localMeta is not null
            ? new BlindSchema { Local = localMeta, Parent = schema }
            : schema;

        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        var nameOwner = new Dictionary<string, uint>(StringComparer.Ordinal);
        var fieldShapes = new Dictionary<uint, uint>();
        Dictionary<uint, ContainerShape>? nestedContainerShapes = null;
        Dictionary<uint, SubMsgAccum>? pendingSubMsgs = null;
        List<uint>? pendingSubMsgOrder = null;

        // Pass 2: Decode every field, enforcing name collisions and wire-shape consistency.
        int pos = 0;
        while (pos < data.Length)
        {
            (uint fnum, OmniBufWireType wt) = OmniBufDecoder.ReadTag(data, ref pos);
            if (fnum == 0)
            {
                _ = OmniBufDecoder.ReadLenSlice(data, ref pos, 0);
                continue;
            }

            string key = activeSchema is not null ? activeSchema.FieldName(fnum) : $"field_{fnum}";
            if (nameOwner.TryGetValue(key, out uint prevOwner) && prevOwner != fnum)
            {
                throw new OmniBufException($"omnibuf: field name collision between #{prevOwner} and #{fnum} on '{key}'");
            }

            nameOwner[key] = fnum;

            uint shape = ReadFieldShape(data, pos, wt, depth, options, out ContainerShape? nestedShape);
            if (fieldShapes.TryGetValue(fnum, out uint prevShape) && prevShape != shape)
            {
                throw new OmniBufException($"omnibuf: field #{fnum} changed wire shape across concatenated occurrences");
            }

            fieldShapes[fnum] = shape;

            if (nestedShape is not null)
            {
                nestedContainerShapes ??= new Dictionary<uint, ContainerShape>();
                if (nestedContainerShapes.TryGetValue(fnum, out ContainerShape? prevNested))
                {
                    if (!TryUnifyContainerShape(prevNested, nestedShape, out ContainerShape? unified))
                    {
                        throw new OmniBufException($"omnibuf: field #{fnum} changed nested container wire shape across concatenated occurrences");
                    }

                    nestedContainerShapes[fnum] = unified!;
                }
                else
                {
                    nestedContainerShapes[fnum] = nestedShape;
                }
            }

            if (wt == OmniBufWireType.SubMsg)
            {
                ulong subByteLen = OmniBufDecoder.ReadVarint(data, ref pos);
                if (subByteLen > (ulong)(data.Length - pos))
                {
                    throw new OmniBufException($"omnibuf: length-prefixed payload ({subByteLen}B) out of bounds at {pos}");
                }

                int subLen = (int)subByteLen;
                int subOffset = pos;
                pos += subLen;

                pendingSubMsgs ??= new Dictionary<uint, SubMsgAccum>();
                pendingSubMsgOrder ??= new List<uint>();
                if (!pendingSubMsgs.TryGetValue(fnum, out SubMsgAccum acc))
                {
                    pendingSubMsgs[fnum] = new SubMsgAccum
                    {
                        FirstOffset = subOffset,
                        FirstLength = subLen,
                        Merged = null,
                        MergedLen = 0,
                    };
                    pendingSubMsgOrder.Add(fnum);
                }
                else
                {
                    ReadOnlySpan<byte> nextSeg = data.Slice(subOffset, subLen);
                    if (acc.Merged is null)
                    {
                        ReadOnlySpan<byte> firstSeg = data.Slice(acc.FirstOffset, acc.FirstLength);
                        OmniBufDecoder.ValidateMessage(firstSeg, options, depth + 1);
                        OmniBufDecoder.ValidateMessage(nextSeg, options, depth + 1);
                        int cap = Math.Max(16, acc.FirstLength + subLen);
                        acc.Merged = new byte[cap];
                        firstSeg.CopyTo(acc.Merged);
                        nextSeg.CopyTo(acc.Merged.AsSpan(acc.FirstLength));
                        acc.MergedLen = acc.FirstLength + subLen;
                    }
                    else
                    {
                        OmniBufDecoder.ValidateMessage(nextSeg, options, depth + 1);
                        int needed = acc.MergedLen + subLen;
                        if (needed > acc.Merged.Length)
                        {
                            var grown = new byte[Math.Max(acc.Merged.Length * 2, needed)];
                            Buffer.BlockCopy(acc.Merged, 0, grown, 0, acc.MergedLen);
                            acc.Merged = grown;
                        }

                        nextSeg.CopyTo(acc.Merged.AsSpan(acc.MergedLen));
                        acc.MergedLen = needed;
                    }

                    pendingSubMsgs[fnum] = acc;
                }

                continue;
            }

            object? val = DecodeValue(data, ref pos, wt, activeSchema?.Child(fnum), depth, options);
            if (wt == OmniBufWireType.Array && result.TryGetValue(key, out object? prevArrObj) && prevArrObj is List<object?> prevList && val is List<object?> nextList)
            {
                options.ValidateCollectionCount((long)prevList.Count + nextList.Count);
                prevList.AddRange(nextList);
            }
            else if (wt == OmniBufWireType.Map && result.TryGetValue(key, out object? prevMapObj) && prevMapObj is Dictionary<string, object?> prevMap && val is Dictionary<string, object?> nextMap)
            {
                foreach (KeyValuePair<string, object?> kv in nextMap)
                {
                    prevMap[kv.Key] = kv.Value;
                }

                options.ValidateCollectionCount(prevMap.Count);
            }
            else
            {
                result[key] = val;
            }
        }

        if (pendingSubMsgOrder is not null && pendingSubMsgs is not null)
        {
            foreach (uint fnum in pendingSubMsgOrder)
            {
                string key = activeSchema is not null ? activeSchema.FieldName(fnum) : $"field_{fnum}";
                SubMsgAccum acc = pendingSubMsgs[fnum];
                ReadOnlySpan<byte> subSpan = acc.Merged is null
                    ? data.Slice(acc.FirstOffset, acc.FirstLength)
                    : acc.Merged.AsSpan(0, acc.MergedLen);
                result[key] = DecodeMessage(subSpan, activeSchema?.Child(fnum), depth + 1, options);
            }
        }

        return result;
    }

    private static uint ReadFieldShape(
        ReadOnlySpan<byte> data,
        int pos,
        OmniBufWireType wt,
        int depth,
        UnmarshalOptions options,
        out ContainerShape? nestedShape)
    {
        nestedShape = null;
        OmniBufWireType norm = wt == OmniBufWireType.BoolTrue ? OmniBufWireType.BoolFalse : wt;
        if (norm == OmniBufWireType.Array)
        {
            int p = pos;
            ReadOnlySpan<byte> body = OmniBufDecoder.ReadLenSlice(data, ref p, 2);
            if (!OmniBufDecoder.TryParseArrayHeader(body, out OmniBufWireType elemWt, out int count, out _))
            {
                throw new OmniBufException("omnibuf: invalid WireArray header");
            }

            options.ValidateCollectionCount(count);
            if (elemWt is OmniBufWireType.Array or OmniBufWireType.Map)
            {
                nestedShape = InspectContainerBodyShape(body, OmniBufWireType.Array, depth + 1, options);
            }

            return (uint)OmniBufWireType.Array | ((uint)elemWt << 8);
        }

        if (norm == OmniBufWireType.Map)
        {
            int p = pos;
            ReadOnlySpan<byte> body = OmniBufDecoder.ReadLenSlice(data, ref p, 3);
            if (!OmniBufDecoder.TryParseMapHeader(body, out OmniBufWireType keyWt, out OmniBufWireType valWt, out int count, out _))
            {
                throw new OmniBufException("omnibuf: invalid WireMap header");
            }

            options.ValidateCollectionCount(count);
            if (valWt is OmniBufWireType.Array or OmniBufWireType.Map)
            {
                nestedShape = InspectContainerBodyShape(body, OmniBufWireType.Map, depth + 1, options);
            }

            return (uint)OmniBufWireType.Map | ((uint)keyWt << 8) | ((uint)valWt << 16);
        }

        return (uint)norm;
    }

    private static ContainerShape InspectContainerBodyShape(
        ReadOnlySpan<byte> body,
        OmniBufWireType containerKind,
        int depth,
        UnmarshalOptions options)
    {
        int maxDepth = options.MaxNestingDepth;
        if (depth > maxDepth)
        {
            throw new OmniBufException($"omnibuf: container nesting depth {depth} exceeds maximum {maxDepth}");
        }

        if (containerKind == OmniBufWireType.Array)
        {
            if (!OmniBufDecoder.TryParseArrayHeader(body, out OmniBufWireType elemWt, out int count, out int p))
            {
                throw new OmniBufException("omnibuf: invalid WireArray header in DecodeBlind");
            }

            options.ValidateCollectionCount(count);
            ContainerShape? unifiedInner = null;
            if (elemWt is OmniBufWireType.Array or OmniBufWireType.Map)
            {
                int minChildLen = elemWt == OmniBufWireType.Array ? 2 : 3;
                for (int i = 0; i < count; i++)
                {
                    ReadOnlySpan<byte> childBody = OmniBufDecoder.ReadLenSlice(body, ref p, minChildLen);
                    ContainerShape elemShape = InspectContainerBodyShape(childBody, elemWt, depth + 1, options);
                    if (unifiedInner is null)
                    {
                        unifiedInner = elemShape;
                    }
                    else if (!TryUnifyContainerShape(unifiedInner, elemShape, out unifiedInner))
                    {
                        throw new OmniBufException("omnibuf: conflicting nested container element wire types in WireArray");
                    }
                }

                if (p != body.Length)
                {
                    throw new OmniBufException("omnibuf: trailing bytes in WireArray");
                }
            }

            return new ContainerShape(OmniBufWireType.Array, elemWt, default, unifiedInner);
        }

        if (!OmniBufDecoder.TryParseMapHeader(body, out OmniBufWireType keyWt, out OmniBufWireType valWt, out int mapCount, out int mp))
        {
            throw new OmniBufException("omnibuf: invalid WireMap header in DecodeBlind");
        }

        options.ValidateCollectionCount(mapCount);
        ContainerShape? unifiedMapInner = null;
        if (valWt is OmniBufWireType.Array or OmniBufWireType.Map)
        {
            int minChildLen = valWt == OmniBufWireType.Array ? 2 : 3;
            for (int i = 0; i < mapCount; i++)
            {
                if (keyWt == OmniBufWireType.BoolFalse)
                {
                    _ = OmniBufDecoder.ReadBoolElement(body, ref mp);
                }
                else
                {
                    OmniBufDecoder.ValidateValue(body, ref mp, keyWt, depth + 1, options);
                }

                ReadOnlySpan<byte> childBody = OmniBufDecoder.ReadLenSlice(body, ref mp, minChildLen);
                ContainerShape valShape = InspectContainerBodyShape(childBody, valWt, depth + 1, options);
                if (unifiedMapInner is null)
                {
                    unifiedMapInner = valShape;
                }
                else if (!TryUnifyContainerShape(unifiedMapInner, valShape, out unifiedMapInner))
                {
                    throw new OmniBufException("omnibuf: conflicting nested container value wire types in WireMap");
                }
            }

            if (mp != body.Length)
            {
                throw new OmniBufException("omnibuf: trailing bytes in WireMap");
            }
        }

        return new ContainerShape(OmniBufWireType.Map, keyWt, valWt, unifiedMapInner);
    }

    private static bool TryUnifyContainerShape(
        ContainerShape a,
        ContainerShape b,
        out ContainerShape? unified)
    {
        if (a.Kind != b.Kind || a.KeyOrElem != b.KeyOrElem || a.Val != b.Val)
        {
            unified = null;
            return false;
        }

        if (a.Inner is null)
        {
            unified = new ContainerShape(a.Kind, a.KeyOrElem, a.Val, b.Inner);
            return true;
        }

        if (b.Inner is null)
        {
            unified = a;
            return true;
        }

        if (!TryUnifyContainerShape(a.Inner, b.Inner, out ContainerShape? innerUnified))
        {
            unified = null;
            return false;
        }

        unified = new ContainerShape(a.Kind, a.KeyOrElem, a.Val, innerUnified);
        return true;
    }

    private static object? DecodeValue(
        ReadOnlySpan<byte> data,
        ref int pos,
        OmniBufWireType wt,
        BlindSchema? childSchema,
        int depth,
        UnmarshalOptions options)
    {
        int maxDepth = options.MaxNestingDepth;
        if (depth > maxDepth)
        {
            throw new OmniBufException($"omnibuf: blind decode depth {depth} exceeds maximum {maxDepth}");
        }

        switch (wt)
        {
            case OmniBufWireType.Uint:
                return OmniBufDecoder.ReadVarint(data, ref pos);

            case OmniBufWireType.Sint:
                return OmniBufConstants.ZigZagDecode64(OmniBufDecoder.ReadVarint(data, ref pos));

            case OmniBufWireType.BoolFalse:
                return false;

            case OmniBufWireType.BoolTrue:
                return true;

            case OmniBufWireType.Fixed32:
                return (ulong)OmniBufDecoder.ReadFixed32(data, ref pos);

            case OmniBufWireType.Sfixed32:
                return (long)unchecked((int)OmniBufDecoder.ReadFixed32(data, ref pos));

            case OmniBufWireType.Float32:
                return OmniBufConstants.UInt32BitsToSingle(OmniBufDecoder.ReadFixed32(data, ref pos));

            case OmniBufWireType.Fixed64:
                return OmniBufDecoder.ReadFixed64(data, ref pos);

            case OmniBufWireType.Sfixed64:
                return unchecked((long)OmniBufDecoder.ReadFixed64(data, ref pos));

            case OmniBufWireType.Float64:
                return OmniBufConstants.UInt64BitsToDouble(OmniBufDecoder.ReadFixed64(data, ref pos));

            case OmniBufWireType.String:
                return OmniBufDecoder.ReadString(data, ref pos);

            case OmniBufWireType.Bytes:
                return OmniBufDecoder.ReadLenSlice(data, ref pos, 0).ToArray();

            case OmniBufWireType.SubMsg:
                {
                    ReadOnlySpan<byte> sub = OmniBufDecoder.ReadLenSlice(data, ref pos, 0);
                    return DecodeMessage(sub, childSchema, depth + 1, options);
                }

            case OmniBufWireType.Array:
                {
                    if (depth + 1 > maxDepth)
                    {
                        throw new OmniBufException($"omnibuf: WireArray depth {depth + 1} exceeds maximum {maxDepth}");
                    }

                    ReadOnlySpan<byte> body = OmniBufDecoder.ReadLenSlice(data, ref pos, 2);
                    if (!OmniBufDecoder.TryParseArrayHeader(body, out OmniBufWireType elemWt, out int count, out int p))
                    {
                        throw new OmniBufException("omnibuf: invalid WireArray header in DecodeBlind");
                    }

                    options.ValidateCollectionCount(count);
                    var items = new List<object?>(Math.Min(count, 4096));
                    for (int i = 0; i < count; i++)
                    {
                        if (elemWt == OmniBufWireType.BoolFalse)
                        {
                            items.Add(OmniBufDecoder.ReadBoolElement(body, ref p));
                        }
                        else
                        {
                            items.Add(DecodeValue(body, ref p, elemWt, childSchema, depth + 1, options));
                        }
                    }

                    if (p != body.Length)
                    {
                        throw new OmniBufException("omnibuf: trailing bytes in WireArray");
                    }

                    return items;
                }

            case OmniBufWireType.Map:
                {
                    if (depth + 1 > maxDepth)
                    {
                        throw new OmniBufException($"omnibuf: WireMap depth {depth + 1} exceeds maximum {maxDepth}");
                    }

                    ReadOnlySpan<byte> body = OmniBufDecoder.ReadLenSlice(data, ref pos, 3);
                    if (!OmniBufDecoder.TryParseMapHeader(body, out OmniBufWireType keyWt, out OmniBufWireType valWt, out int count, out int p))
                    {
                        throw new OmniBufException("omnibuf: invalid WireMap header in DecodeBlind");
                    }

                    options.ValidateCollectionCount(count);
                    var map = new Dictionary<string, object?>(Math.Min(count, 4096), StringComparer.Ordinal);
                    for (int i = 0; i < count; i++)
                    {
                        object? keyObj = keyWt == OmniBufWireType.BoolFalse
                            ? OmniBufDecoder.ReadBoolElement(body, ref p)
                            : DecodeValue(body, ref p, keyWt, null, depth + 1, options);
                        string keyStr = FormatMapKey(keyObj);

                        object? valObj = valWt == OmniBufWireType.BoolFalse
                            ? OmniBufDecoder.ReadBoolElement(body, ref p)
                            : DecodeValue(body, ref p, valWt, childSchema, depth + 1, options);
                        map[keyStr] = valObj;
                    }

                    if (p != body.Length)
                    {
                        throw new OmniBufException("omnibuf: trailing bytes in WireMap");
                    }

                    return map;
                }

            case OmniBufWireType.Extended:
                _ = OmniBufDecoder.ReadLenSlice(data, ref pos, 1);
                throw new OmniBufException("omnibuf: unsupported WireExtended in DecodeBlind");

            default:
                throw new OmniBufException($"omnibuf: unsupported wire type {(byte)wt}");
        }
    }

    private static string FormatMapKey(object? keyObj) => keyObj switch
    {
        string s => s,
        bool b => b ? "true" : "false",
        ulong u => u.ToString(CultureInfo.InvariantCulture),
        long i => i.ToString(CultureInfo.InvariantCulture),
        _ => Convert.ToString(keyObj, CultureInfo.InvariantCulture) ?? string.Empty,
    };

    private static bool ContainsNonFiniteFloat(object? value)
    {
        switch (value)
        {
            case float f:
                return !float.IsFinite(f);
            case double d:
                return !double.IsFinite(d);
            case List<object?> list:
                for (int i = 0; i < list.Count; i++)
                {
                    if (ContainsNonFiniteFloat(list[i]))
                    {
                        return true;
                    }
                }

                return false;
            case Dictionary<string, object?> dict:
                foreach (object? v in dict.Values)
                {
                    if (ContainsNonFiniteFloat(v))
                    {
                        return true;
                    }
                }

                return false;
            default:
                return false;
        }
    }

    private static void WriteJsonValue(StringBuilder sb, object? value)
    {
        switch (value)
        {
            case null:
                sb.Append("null");
                break;

            case bool b:
                sb.Append(b ? "true" : "false");
                break;

            case ulong u:
                sb.Append(u.ToString(CultureInfo.InvariantCulture));
                break;

            case long i:
                sb.Append(i.ToString(CultureInfo.InvariantCulture));
                break;

            case float f:
                {
                    bool isNeg = BitConverter.SingleToInt32Bits(f) < 0;
                    string shortest = f.ToString("G", CultureInfo.InvariantCulture);
                    WriteCanonicalFloatJson(sb, f == 0f, isNeg, f, shortest);
                    break;
                }

            case double d:
                {
                    bool isNeg = BitConverter.DoubleToInt64Bits(d) < 0;
                    string shortest = d.ToString("G", CultureInfo.InvariantCulture);
                    WriteCanonicalFloatJson(sb, d == 0d, isNeg, d, shortest);
                    break;
                }

            case string s:
                WriteJsonString(sb, s);
                break;

            case byte[] bytes:
                sb.Append('"');
                sb.Append(Convert.ToBase64String(bytes));
                sb.Append('"');
                break;

            case List<object?> list:
                sb.Append('[');
                for (int i = 0; i < list.Count; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(',');
                    }

                    WriteJsonValue(sb, list[i]);
                }

                sb.Append(']');
                break;

            case Dictionary<string, object?> dict:
                sb.Append('{');
                var keys = new List<string>(dict.Keys);
                keys.Sort(Utf8OrdinalStringComparer.Instance);
                for (int i = 0; i < keys.Count; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(',');
                    }

                    string k = keys[i];
                    WriteJsonString(sb, k);
                    sb.Append(':');
                    WriteJsonValue(sb, dict[k]);
                }

                sb.Append('}');
                break;

            default:
                throw new OmniBufException($"omnibuf: unsupported blind JSON value type {value.GetType()}");
        }
    }

    private static void WriteJsonString(StringBuilder sb, string s)
    {
        sb.Append('"');
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            switch (c)
            {
                case '"':
                    sb.Append("\\\"");
                    break;
                case '\\':
                    sb.Append("\\\\");
                    break;
                case '\b':
                    sb.Append("\\b");
                    break;
                case '\f':
                    sb.Append("\\f");
                    break;
                case '\n':
                    sb.Append("\\n");
                    break;
                case '\r':
                    sb.Append("\\r");
                    break;
                case '\t':
                    sb.Append("\\t");
                    break;
                default:
                    if (c < 0x20)
                    {
                        sb.Append("\\u");
                        sb.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(c);
                    }

                    break;
            }
        }

        sb.Append('"');
    }

    private static void WriteCanonicalFloatJson(
        StringBuilder sb,
        bool isZero,
        bool isNeg,
        double value,
        string shortest)
    {
        if (isZero)
        {
            sb.Append(isNeg ? "-0" : "0");
            return;
        }

        double abs = Math.Abs(value);
        if (abs >= 1e-6d && abs < 1e21d)
        {
            int eIdx = shortest.IndexOf('e');
            if (eIdx < 0)
            {
                eIdx = shortest.IndexOf('E');
            }

            if (eIdx < 0)
            {
                sb.Append(shortest);
                return;
            }

            ReadOnlySpan<char> span = shortest.AsSpan();
            ReadOnlySpan<char> mant = span.Slice(isNeg ? 1 : 0, eIdx - (isNeg ? 1 : 0));
            int exp = int.Parse(span.Slice(eIdx + 1), NumberStyles.Integer, CultureInfo.InvariantCulture);
            int dotIdx = mant.IndexOf('.');
            string digits = dotIdx >= 0
                ? string.Concat(mant.Slice(0, dotIdx).ToString(), mant.Slice(dotIdx + 1).ToString())
                : mant.ToString();
            int intDigits = (dotIdx >= 0 ? dotIdx : mant.Length) + exp;
            if (isNeg)
            {
                sb.Append('-');
            }

            if (intDigits <= 0)
            {
                sb.Append("0.");
                sb.Append('0', -intDigits);
                sb.Append(digits);
            }
            else if (intDigits >= digits.Length)
            {
                sb.Append(digits);
                sb.Append('0', intDigits - digits.Length);
            }
            else
            {
                sb.Append(digits, 0, intDigits);
                sb.Append('.');
                sb.Append(digits, intDigits, digits.Length - intDigits);
            }

            return;
        }

        sb.Append(shortest);
    }
}
