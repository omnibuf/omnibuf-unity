using System;
using System.Collections.Generic;
using OmniBuf;

#if UNITY_5_3_OR_NEWER
using UnityEngine;
#else
using OmniBuf.Unity.Math;
#endif

namespace OmniBuf.Unity;

/// <summary>
/// Allocation-free OmniBuf binary codecs for Unity math and value types
/// (Vector2, Vector3, Vector4, Quaternion, Color, Color32, Bounds, Rect).
/// </summary>
public static class OmniBufUnityMath
{
    private const byte TagF1Float32 = 0x31; // ((1 << 4) | 8) << 1 | 1
    private const byte TagF2Float32 = 0x51; // ((2 << 4) | 8) << 1 | 1
    private const byte TagF3Float32 = 0x71; // ((3 << 4) | 8) << 1 | 1
    private const byte TagF4Float32 = 0x91; // ((4 << 4) | 8) << 1 | 1

    private const byte TagF1Uint = 0x21; // ((1 << 4) | 0) << 1 | 1
    private const byte TagF2Uint = 0x41; // ((2 << 4) | 0) << 1 | 1
    private const byte TagF3Uint = 0x61; // ((3 << 4) | 0) << 1 | 1
    private const byte TagF4Uint = 0x81; // ((4 << 4) | 0) << 1 | 1

    private const byte TagF1SubMsg = 0x39; // ((1 << 4) | 12) << 1 | 1
    private const byte TagF2SubMsg = 0x59; // ((2 << 4) | 12) << 1 | 1

    // Vector2

    public static void WriteVector2Fields(OmniBufEncoder encoder, Vector2 value)
    {
        if (encoder is null)
        {
            throw new ArgumentNullException(nameof(encoder));
        }

        encoder.WriteFloat32FieldTag1(TagF1Float32, value.x);
        encoder.WriteFloat32FieldTag1(TagF2Float32, value.y);
    }

    public static void WriteVector2Field(OmniBufEncoder encoder, uint fieldNum, Vector2 value)
    {
        if (encoder is null)
        {
            throw new ArgumentNullException(nameof(encoder));
        }

        encoder.BeginSubMsgField(fieldNum);
        WriteVector2Fields(encoder, value);
        encoder.EndSubMsg();
    }

    public static void WriteVector2Element(OmniBufEncoder encoder, Vector2 value)
    {
        if (encoder is null)
        {
            throw new ArgumentNullException(nameof(encoder));
        }

        encoder.BeginContainer();
        WriteVector2Fields(encoder, value);
        encoder.EndContainer();
    }

    public static byte[] MarshalVector2(Vector2 value, MarshalOptions options = default)
    {
        OmniBufEncoder enc = OmniBufEncoder.RentThreadLocal(out bool rented);
        try
        {
            if (options.SelfDescribing)
            {
                SchemaMeta.WriteField0(enc, BuildVector2SchemaMeta(), options.Deterministic);
            }

            WriteVector2Fields(enc, value);
            return enc.ToArray();
        }
        finally
        {
            OmniBufEncoder.ReturnThreadLocal(enc, rented);
        }
    }

    public static Vector2 ReadVector2(ReadOnlySpan<byte> data, int depth = 0, UnmarshalOptions options = default) =>
        ReadVector2(data, default, depth, options);

    public static Vector2 ReadVector2(ReadOnlySpan<byte> data, Vector2 initial, int depth = 0, UnmarshalOptions options = default)
    {
        if (depth == 0)
        {
            options.ValidateMessageLength(data.Length);
        }

        if (depth > options.MaxNestingDepth)
        {
            OmniBufDecoder.ThrowMaxDepthExceeded(depth, options.MaxNestingDepth);
        }

        float x = initial.x;
        float y = initial.y;
        int pos = 0;
        while (pos < data.Length)
        {
            (uint fnum, OmniBufWireType wt) = OmniBufDecoder.ReadTag(data, ref pos);
            if (fnum == 0)
            {
                SchemaMeta.ValidateField0(data, ref pos, wt, depth, options);
                continue;
            }

            if (fnum == 1 && wt == OmniBufWireType.Float32)
            {
                x = OmniBufConstants.UInt32BitsToSingle(OmniBufDecoder.ReadFixed32(data, ref pos));
            }
            else if (fnum == 2 && wt == OmniBufWireType.Float32)
            {
                y = OmniBufConstants.UInt32BitsToSingle(OmniBufDecoder.ReadFixed32(data, ref pos));
            }
            else
            {
                OmniBufDecoder.ValidateValue(data, ref pos, wt, depth, options);
            }
        }

        return new Vector2(x, y);
    }

    public static SchemaMeta BuildVector2SchemaMeta() => new()
    {
        TypeName = "UnityEngine.Vector2",
        Fields = new Dictionary<uint, string>
        {
            [1u] = "x",
            [2u] = "y",
        },
    };

    // Vector3

    public static void WriteVector3Fields(OmniBufEncoder encoder, Vector3 value)
    {
        if (encoder is null)
        {
            throw new ArgumentNullException(nameof(encoder));
        }

        encoder.WriteFloat32FieldTag1(TagF1Float32, value.x);
        encoder.WriteFloat32FieldTag1(TagF2Float32, value.y);
        encoder.WriteFloat32FieldTag1(TagF3Float32, value.z);
    }

    public static void WriteVector3Field(OmniBufEncoder encoder, uint fieldNum, Vector3 value)
    {
        if (encoder is null)
        {
            throw new ArgumentNullException(nameof(encoder));
        }

        encoder.BeginSubMsgField(fieldNum);
        WriteVector3Fields(encoder, value);
        encoder.EndSubMsg();
    }

    public static void WriteVector3Element(OmniBufEncoder encoder, Vector3 value)
    {
        if (encoder is null)
        {
            throw new ArgumentNullException(nameof(encoder));
        }

        encoder.BeginContainer();
        WriteVector3Fields(encoder, value);
        encoder.EndContainer();
    }

    public static byte[] MarshalVector3(Vector3 value, MarshalOptions options = default)
    {
        OmniBufEncoder enc = OmniBufEncoder.RentThreadLocal(out bool rented);
        try
        {
            if (options.SelfDescribing)
            {
                SchemaMeta.WriteField0(enc, BuildVector3SchemaMeta(), options.Deterministic);
            }

            WriteVector3Fields(enc, value);
            return enc.ToArray();
        }
        finally
        {
            OmniBufEncoder.ReturnThreadLocal(enc, rented);
        }
    }

    public static Vector3 ReadVector3(ReadOnlySpan<byte> data, int depth = 0, UnmarshalOptions options = default) =>
        ReadVector3(data, default, depth, options);

    public static Vector3 ReadVector3(ReadOnlySpan<byte> data, Vector3 initial, int depth = 0, UnmarshalOptions options = default)
    {
        if (depth == 0)
        {
            options.ValidateMessageLength(data.Length);
        }

        if (depth > options.MaxNestingDepth)
        {
            OmniBufDecoder.ThrowMaxDepthExceeded(depth, options.MaxNestingDepth);
        }

        float x = initial.x;
        float y = initial.y;
        float z = initial.z;
        int pos = 0;
        while (pos < data.Length)
        {
            (uint fnum, OmniBufWireType wt) = OmniBufDecoder.ReadTag(data, ref pos);
            if (fnum == 0)
            {
                SchemaMeta.ValidateField0(data, ref pos, wt, depth, options);
                continue;
            }

            if (fnum == 1 && wt == OmniBufWireType.Float32)
            {
                x = OmniBufConstants.UInt32BitsToSingle(OmniBufDecoder.ReadFixed32(data, ref pos));
            }
            else if (fnum == 2 && wt == OmniBufWireType.Float32)
            {
                y = OmniBufConstants.UInt32BitsToSingle(OmniBufDecoder.ReadFixed32(data, ref pos));
            }
            else if (fnum == 3 && wt == OmniBufWireType.Float32)
            {
                z = OmniBufConstants.UInt32BitsToSingle(OmniBufDecoder.ReadFixed32(data, ref pos));
            }
            else
            {
                OmniBufDecoder.ValidateValue(data, ref pos, wt, depth, options);
            }
        }

        return new Vector3(x, y, z);
    }

    public static SchemaMeta BuildVector3SchemaMeta() => new()
    {
        TypeName = "UnityEngine.Vector3",
        Fields = new Dictionary<uint, string>
        {
            [1u] = "x",
            [2u] = "y",
            [3u] = "z",
        },
    };

    // Vector4

    public static void WriteVector4Fields(OmniBufEncoder encoder, Vector4 value)
    {
        if (encoder is null)
        {
            throw new ArgumentNullException(nameof(encoder));
        }

        encoder.WriteFloat32FieldTag1(TagF1Float32, value.x);
        encoder.WriteFloat32FieldTag1(TagF2Float32, value.y);
        encoder.WriteFloat32FieldTag1(TagF3Float32, value.z);
        encoder.WriteFloat32FieldTag1(TagF4Float32, value.w);
    }

    public static void WriteVector4Field(OmniBufEncoder encoder, uint fieldNum, Vector4 value)
    {
        if (encoder is null)
        {
            throw new ArgumentNullException(nameof(encoder));
        }

        encoder.BeginSubMsgField(fieldNum);
        WriteVector4Fields(encoder, value);
        encoder.EndSubMsg();
    }

    public static void WriteVector4Element(OmniBufEncoder encoder, Vector4 value)
    {
        if (encoder is null)
        {
            throw new ArgumentNullException(nameof(encoder));
        }

        encoder.BeginContainer();
        WriteVector4Fields(encoder, value);
        encoder.EndContainer();
    }

    public static byte[] MarshalVector4(Vector4 value, MarshalOptions options = default)
    {
        OmniBufEncoder enc = OmniBufEncoder.RentThreadLocal(out bool rented);
        try
        {
            if (options.SelfDescribing)
            {
                SchemaMeta.WriteField0(enc, BuildVector4SchemaMeta(), options.Deterministic);
            }

            WriteVector4Fields(enc, value);
            return enc.ToArray();
        }
        finally
        {
            OmniBufEncoder.ReturnThreadLocal(enc, rented);
        }
    }

    public static Vector4 ReadVector4(ReadOnlySpan<byte> data, int depth = 0, UnmarshalOptions options = default) =>
        ReadVector4(data, default, depth, options);

    public static Vector4 ReadVector4(ReadOnlySpan<byte> data, Vector4 initial, int depth = 0, UnmarshalOptions options = default)
    {
        float x = initial.x;
        float y = initial.y;
        float z = initial.z;
        float w = initial.w;
        ReadFloat4(data, depth, options, ref x, ref y, ref z, ref w);
        return new Vector4(x, y, z, w);
    }

    public static SchemaMeta BuildVector4SchemaMeta() => new()
    {
        TypeName = "UnityEngine.Vector4",
        Fields = new Dictionary<uint, string>
        {
            [1u] = "x",
            [2u] = "y",
            [3u] = "z",
            [4u] = "w",
        },
    };

    // Quaternion

    public static void WriteQuaternionFields(OmniBufEncoder encoder, Quaternion value)
    {
        if (encoder is null)
        {
            throw new ArgumentNullException(nameof(encoder));
        }

        encoder.WriteFloat32FieldTag1(TagF1Float32, value.x);
        encoder.WriteFloat32FieldTag1(TagF2Float32, value.y);
        encoder.WriteFloat32FieldTag1(TagF3Float32, value.z);
        encoder.WriteFloat32FieldTag1(TagF4Float32, value.w);
    }

    public static void WriteQuaternionField(OmniBufEncoder encoder, uint fieldNum, Quaternion value)
    {
        if (encoder is null)
        {
            throw new ArgumentNullException(nameof(encoder));
        }

        encoder.BeginSubMsgField(fieldNum);
        WriteQuaternionFields(encoder, value);
        encoder.EndSubMsg();
    }

    public static void WriteQuaternionElement(OmniBufEncoder encoder, Quaternion value)
    {
        if (encoder is null)
        {
            throw new ArgumentNullException(nameof(encoder));
        }

        encoder.BeginContainer();
        WriteQuaternionFields(encoder, value);
        encoder.EndContainer();
    }

    public static byte[] MarshalQuaternion(Quaternion value, MarshalOptions options = default)
    {
        OmniBufEncoder enc = OmniBufEncoder.RentThreadLocal(out bool rented);
        try
        {
            if (options.SelfDescribing)
            {
                SchemaMeta.WriteField0(enc, BuildQuaternionSchemaMeta(), options.Deterministic);
            }

            WriteQuaternionFields(enc, value);
            return enc.ToArray();
        }
        finally
        {
            OmniBufEncoder.ReturnThreadLocal(enc, rented);
        }
    }

    public static Quaternion ReadQuaternion(ReadOnlySpan<byte> data, int depth = 0, UnmarshalOptions options = default) =>
        ReadQuaternion(data, default, depth, options);

    public static Quaternion ReadQuaternion(ReadOnlySpan<byte> data, Quaternion initial, int depth = 0, UnmarshalOptions options = default)
    {
        float x = initial.x;
        float y = initial.y;
        float z = initial.z;
        float w = initial.w;
        ReadFloat4(data, depth, options, ref x, ref y, ref z, ref w);
        return new Quaternion(x, y, z, w);
    }

    public static SchemaMeta BuildQuaternionSchemaMeta() => new()
    {
        TypeName = "UnityEngine.Quaternion",
        Fields = new Dictionary<uint, string>
        {
            [1u] = "x",
            [2u] = "y",
            [3u] = "z",
            [4u] = "w",
        },
    };

    // Color

    public static void WriteColorFields(OmniBufEncoder encoder, Color value)
    {
        if (encoder is null)
        {
            throw new ArgumentNullException(nameof(encoder));
        }

        encoder.WriteFloat32FieldTag1(TagF1Float32, value.r);
        encoder.WriteFloat32FieldTag1(TagF2Float32, value.g);
        encoder.WriteFloat32FieldTag1(TagF3Float32, value.b);
        encoder.WriteFloat32FieldTag1(TagF4Float32, value.a);
    }

    public static void WriteColorField(OmniBufEncoder encoder, uint fieldNum, Color value)
    {
        if (encoder is null)
        {
            throw new ArgumentNullException(nameof(encoder));
        }

        encoder.BeginSubMsgField(fieldNum);
        WriteColorFields(encoder, value);
        encoder.EndSubMsg();
    }

    public static void WriteColorElement(OmniBufEncoder encoder, Color value)
    {
        if (encoder is null)
        {
            throw new ArgumentNullException(nameof(encoder));
        }

        encoder.BeginContainer();
        WriteColorFields(encoder, value);
        encoder.EndContainer();
    }

    public static byte[] MarshalColor(Color value, MarshalOptions options = default)
    {
        OmniBufEncoder enc = OmniBufEncoder.RentThreadLocal(out bool rented);
        try
        {
            if (options.SelfDescribing)
            {
                SchemaMeta.WriteField0(enc, BuildColorSchemaMeta(), options.Deterministic);
            }

            WriteColorFields(enc, value);
            return enc.ToArray();
        }
        finally
        {
            OmniBufEncoder.ReturnThreadLocal(enc, rented);
        }
    }

    public static Color ReadColor(ReadOnlySpan<byte> data, int depth = 0, UnmarshalOptions options = default) =>
        ReadColor(data, default, depth, options);

    public static Color ReadColor(ReadOnlySpan<byte> data, Color initial, int depth = 0, UnmarshalOptions options = default)
    {
        float r = initial.r;
        float g = initial.g;
        float b = initial.b;
        float a = initial.a;
        ReadFloat4(data, depth, options, ref r, ref g, ref b, ref a);
        return new Color(r, g, b, a);
    }

    public static SchemaMeta BuildColorSchemaMeta() => new()
    {
        TypeName = "UnityEngine.Color",
        Fields = new Dictionary<uint, string>
        {
            [1u] = "r",
            [2u] = "g",
            [3u] = "b",
            [4u] = "a",
        },
    };

    // Color32

    public static void WriteColor32Fields(OmniBufEncoder encoder, Color32 value)
    {
        if (encoder is null)
        {
            throw new ArgumentNullException(nameof(encoder));
        }

        encoder.WriteUintFieldTag1(TagF1Uint, value.r);
        encoder.WriteUintFieldTag1(TagF2Uint, value.g);
        encoder.WriteUintFieldTag1(TagF3Uint, value.b);
        encoder.WriteUintFieldTag1(TagF4Uint, value.a);
    }

    public static void WriteColor32Field(OmniBufEncoder encoder, uint fieldNum, Color32 value)
    {
        if (encoder is null)
        {
            throw new ArgumentNullException(nameof(encoder));
        }

        encoder.BeginSubMsgField(fieldNum);
        WriteColor32Fields(encoder, value);
        encoder.EndSubMsg();
    }

    public static void WriteColor32Element(OmniBufEncoder encoder, Color32 value)
    {
        if (encoder is null)
        {
            throw new ArgumentNullException(nameof(encoder));
        }

        encoder.BeginContainer();
        WriteColor32Fields(encoder, value);
        encoder.EndContainer();
    }

    public static byte[] MarshalColor32(Color32 value, MarshalOptions options = default)
    {
        OmniBufEncoder enc = OmniBufEncoder.RentThreadLocal(out bool rented);
        try
        {
            if (options.SelfDescribing)
            {
                SchemaMeta.WriteField0(enc, BuildColor32SchemaMeta(), options.Deterministic);
            }

            WriteColor32Fields(enc, value);
            return enc.ToArray();
        }
        finally
        {
            OmniBufEncoder.ReturnThreadLocal(enc, rented);
        }
    }

    public static Color32 ReadColor32(ReadOnlySpan<byte> data, int depth = 0, UnmarshalOptions options = default) =>
        ReadColor32(data, default, depth, options);

    public static Color32 ReadColor32(ReadOnlySpan<byte> data, Color32 initial, int depth = 0, UnmarshalOptions options = default)
    {
        if (depth == 0)
        {
            options.ValidateMessageLength(data.Length);
        }

        if (depth > options.MaxNestingDepth)
        {
            OmniBufDecoder.ThrowMaxDepthExceeded(depth, options.MaxNestingDepth);
        }

        byte r = initial.r;
        byte g = initial.g;
        byte b = initial.b;
        byte a = initial.a;
        int pos = 0;
        while (pos < data.Length)
        {
            (uint fnum, OmniBufWireType wt) = OmniBufDecoder.ReadTag(data, ref pos);
            if (fnum == 0)
            {
                SchemaMeta.ValidateField0(data, ref pos, wt, depth, options);
                continue;
            }

            if (fnum is >= 1 and <= 4 && wt == OmniBufWireType.Uint)
            {
                ulong v = OmniBufDecoder.ReadVarint(data, ref pos);
                if (v > byte.MaxValue)
                {
                    throw new OmniBufException($"omnibuf: Color32 channel overflow ({v})");
                }

                switch (fnum)
                {
                    case 1:
                        r = (byte)v;
                        break;
                    case 2:
                        g = (byte)v;
                        break;
                    case 3:
                        b = (byte)v;
                        break;
                    case 4:
                        a = (byte)v;
                        break;
                }
            }
            else
            {
                OmniBufDecoder.ValidateValue(data, ref pos, wt, depth, options);
            }
        }

        return new Color32(r, g, b, a);
    }

    public static SchemaMeta BuildColor32SchemaMeta() => new()
    {
        TypeName = "UnityEngine.Color32",
        Fields = new Dictionary<uint, string>
        {
            [1u] = "r",
            [2u] = "g",
            [3u] = "b",
            [4u] = "a",
        },
    };

    // Bounds

    public static void WriteBoundsFields(OmniBufEncoder encoder, Bounds value)
    {
        if (encoder is null)
        {
            throw new ArgumentNullException(nameof(encoder));
        }

        encoder.BeginSubMsgFieldTag1(TagF1SubMsg);
        WriteVector3Fields(encoder, value.center);
        encoder.EndSubMsg();

        encoder.BeginSubMsgFieldTag1(TagF2SubMsg);
        WriteVector3Fields(encoder, value.size);
        encoder.EndSubMsg();
    }

    public static void WriteBoundsField(OmniBufEncoder encoder, uint fieldNum, Bounds value)
    {
        if (encoder is null)
        {
            throw new ArgumentNullException(nameof(encoder));
        }

        encoder.BeginSubMsgField(fieldNum);
        WriteBoundsFields(encoder, value);
        encoder.EndSubMsg();
    }

    public static void WriteBoundsElement(OmniBufEncoder encoder, Bounds value)
    {
        if (encoder is null)
        {
            throw new ArgumentNullException(nameof(encoder));
        }

        encoder.BeginContainer();
        WriteBoundsFields(encoder, value);
        encoder.EndContainer();
    }

    public static byte[] MarshalBounds(Bounds value, MarshalOptions options = default)
    {
        OmniBufEncoder enc = OmniBufEncoder.RentThreadLocal(out bool rented);
        try
        {
            if (options.SelfDescribing)
            {
                SchemaMeta.WriteField0(enc, BuildBoundsSchemaMeta(), options.Deterministic);
            }

            WriteBoundsFields(enc, value);
            return enc.ToArray();
        }
        finally
        {
            OmniBufEncoder.ReturnThreadLocal(enc, rented);
        }
    }

    public static Bounds ReadBounds(ReadOnlySpan<byte> data, int depth = 0, UnmarshalOptions options = default) =>
        ReadBounds(data, default, depth, options);

    public static Bounds ReadBounds(ReadOnlySpan<byte> data, Bounds initial, int depth = 0, UnmarshalOptions options = default)
    {
        if (depth == 0)
        {
            options.ValidateMessageLength(data.Length);
        }

        if (depth > options.MaxNestingDepth)
        {
            OmniBufDecoder.ThrowMaxDepthExceeded(depth, options.MaxNestingDepth);
        }

        Vector3 center = initial.center;
        Vector3 size = initial.size;
        int pos = 0;
        while (pos < data.Length)
        {
            (uint fnum, OmniBufWireType wt) = OmniBufDecoder.ReadTag(data, ref pos);
            if (fnum == 0)
            {
                SchemaMeta.ValidateField0(data, ref pos, wt, depth, options);
                continue;
            }

            if (fnum == 1 && wt == OmniBufWireType.SubMsg)
            {
                ReadOnlySpan<byte> sub = OmniBufDecoder.ReadLenSlice(data, ref pos, 0);
                center = ReadVector3(sub, center, depth + 1, options);
            }
            else if (fnum == 2 && wt == OmniBufWireType.SubMsg)
            {
                ReadOnlySpan<byte> sub = OmniBufDecoder.ReadLenSlice(data, ref pos, 0);
                size = ReadVector3(sub, size, depth + 1, options);
            }
            else
            {
                OmniBufDecoder.ValidateValue(data, ref pos, wt, depth, options);
            }
        }

        return new Bounds(center, size);
    }

    public static SchemaMeta BuildBoundsSchemaMeta() => new()
    {
        TypeName = "UnityEngine.Bounds",
        Fields = new Dictionary<uint, string>
        {
            [1u] = "center",
            [2u] = "size",
        },
        Children = new Dictionary<uint, SchemaMeta>
        {
            [1u] = BuildVector3SchemaMeta(),
            [2u] = BuildVector3SchemaMeta(),
        },
    };

    // Rect

    public static void WriteRectFields(OmniBufEncoder encoder, Rect value)
    {
        if (encoder is null)
        {
            throw new ArgumentNullException(nameof(encoder));
        }

        encoder.WriteFloat32FieldTag1(TagF1Float32, value.x);
        encoder.WriteFloat32FieldTag1(TagF2Float32, value.y);
        encoder.WriteFloat32FieldTag1(TagF3Float32, value.width);
        encoder.WriteFloat32FieldTag1(TagF4Float32, value.height);
    }

    public static void WriteRectField(OmniBufEncoder encoder, uint fieldNum, Rect value)
    {
        if (encoder is null)
        {
            throw new ArgumentNullException(nameof(encoder));
        }

        encoder.BeginSubMsgField(fieldNum);
        WriteRectFields(encoder, value);
        encoder.EndSubMsg();
    }

    public static void WriteRectElement(OmniBufEncoder encoder, Rect value)
    {
        if (encoder is null)
        {
            throw new ArgumentNullException(nameof(encoder));
        }

        encoder.BeginContainer();
        WriteRectFields(encoder, value);
        encoder.EndContainer();
    }

    public static byte[] MarshalRect(Rect value, MarshalOptions options = default)
    {
        OmniBufEncoder enc = OmniBufEncoder.RentThreadLocal(out bool rented);
        try
        {
            if (options.SelfDescribing)
            {
                SchemaMeta.WriteField0(enc, BuildRectSchemaMeta(), options.Deterministic);
            }

            WriteRectFields(enc, value);
            return enc.ToArray();
        }
        finally
        {
            OmniBufEncoder.ReturnThreadLocal(enc, rented);
        }
    }

    public static Rect ReadRect(ReadOnlySpan<byte> data, int depth = 0, UnmarshalOptions options = default) =>
        ReadRect(data, default, depth, options);

    public static Rect ReadRect(ReadOnlySpan<byte> data, Rect initial, int depth = 0, UnmarshalOptions options = default)
    {
        float x = initial.x;
        float y = initial.y;
        float width = initial.width;
        float height = initial.height;
        ReadFloat4(data, depth, options, ref x, ref y, ref width, ref height);
        return new Rect(x, y, width, height);
    }

    public static SchemaMeta BuildRectSchemaMeta() => new()
    {
        TypeName = "UnityEngine.Rect",
        Fields = new Dictionary<uint, string>
        {
            [1u] = "x",
            [2u] = "y",
            [3u] = "width",
            [4u] = "height",
        },
    };

    private static void ReadFloat4(
        ReadOnlySpan<byte> data,
        int depth,
        UnmarshalOptions options,
        ref float f1,
        ref float f2,
        ref float f3,
        ref float f4)
    {
        if (depth == 0)
        {
            options.ValidateMessageLength(data.Length);
        }

        if (depth > options.MaxNestingDepth)
        {
            OmniBufDecoder.ThrowMaxDepthExceeded(depth, options.MaxNestingDepth);
        }

        int pos = 0;
        while (pos < data.Length)
        {
            (uint fnum, OmniBufWireType wt) = OmniBufDecoder.ReadTag(data, ref pos);
            if (fnum == 0)
            {
                SchemaMeta.ValidateField0(data, ref pos, wt, depth, options);
                continue;
            }

            if (fnum == 1 && wt == OmniBufWireType.Float32)
            {
                f1 = OmniBufConstants.UInt32BitsToSingle(OmniBufDecoder.ReadFixed32(data, ref pos));
            }
            else if (fnum == 2 && wt == OmniBufWireType.Float32)
            {
                f2 = OmniBufConstants.UInt32BitsToSingle(OmniBufDecoder.ReadFixed32(data, ref pos));
            }
            else if (fnum == 3 && wt == OmniBufWireType.Float32)
            {
                f3 = OmniBufConstants.UInt32BitsToSingle(OmniBufDecoder.ReadFixed32(data, ref pos));
            }
            else if (fnum == 4 && wt == OmniBufWireType.Float32)
            {
                f4 = OmniBufConstants.UInt32BitsToSingle(OmniBufDecoder.ReadFixed32(data, ref pos));
            }
            else
            {
                OmniBufDecoder.ValidateValue(data, ref pos, wt, depth, options);
            }
        }
    }
}
