#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using OmniBuf;
using UnityEngine;

namespace OmniBuf.Unity
{
    /// <summary>
    /// UnityEngine math and value type codecs for OmniBuf v1 packets.
    /// Compatible with Unity 2022.3 LTS, Unity 6 LTS, Unity 7 CoreCLR, and IL2CPP/AOT builds.
    /// </summary>
    public static class OmniBufUnityMath
    {
        private const byte TagF1Float32 = 0x31;
        private const byte TagF2Float32 = 0x51;
        private const byte TagF3Float32 = 0x71;
        private const byte TagF4Float32 = 0x91;

        private const byte TagF1Uint = 0x21;
        private const byte TagF2Uint = 0x41;
        private const byte TagF3Uint = 0x61;
        private const byte TagF4Uint = 0x81;

        private const byte TagF1SubMsg = 0x39;
        private const byte TagF2SubMsg = 0x59;

        public static void WriteVector2Fields(OmniBufEncoder encoder, Vector2 value)
        {
            if (encoder == null) throw new ArgumentNullException(nameof(encoder));
            encoder.WriteFloat32FieldTag1(TagF1Float32, value.x);
            encoder.WriteFloat32FieldTag1(TagF2Float32, value.y);
        }

        public static void WriteVector2Field(OmniBufEncoder encoder, uint fieldNum, Vector2 value)
        {
            if (encoder == null) throw new ArgumentNullException(nameof(encoder));
            encoder.BeginSubMsgField(fieldNum);
            WriteVector2Fields(encoder, value);
            encoder.EndSubMsg();
        }

        public static void WriteVector2Element(OmniBufEncoder encoder, Vector2 value)
        {
            if (encoder == null) throw new ArgumentNullException(nameof(encoder));
            encoder.BeginContainer();
            WriteVector2Fields(encoder, value);
            encoder.EndContainer();
        }

        public static Vector2 ReadVector2(ReadOnlySpan<byte> data, int depth = 0, UnmarshalOptions options = default) =>
            ReadVector2(data, default, depth, options);

        public static Vector2 ReadVector2(ReadOnlySpan<byte> data, Vector2 initial, int depth = 0, UnmarshalOptions options = default)
        {
            if (depth == 0) options.ValidateMessageLength(data.Length);
            if (depth > options.MaxNestingDepth) OmniBufDecoder.ThrowMaxDepthExceeded(depth, options.MaxNestingDepth);
            float x = initial.x;
            float y = initial.y;
            int pos = 0;
            while (pos < data.Length)
            {
                (uint fnum, OmniBufWireType wt) = OmniBufDecoder.ReadTag(data, ref pos);
                if (fnum == 0) { SchemaMeta.ValidateField0(data, ref pos, wt, depth, options); continue; }
                if (fnum == 1 && wt == OmniBufWireType.Float32) x = OmniBufConstants.UInt32BitsToSingle(OmniBufDecoder.ReadFixed32(data, ref pos));
                else if (fnum == 2 && wt == OmniBufWireType.Float32) y = OmniBufConstants.UInt32BitsToSingle(OmniBufDecoder.ReadFixed32(data, ref pos));
                else OmniBufDecoder.ValidateValue(data, ref pos, wt, depth, options);
            }

            return new Vector2(x, y);
        }

        public static SchemaMeta BuildVector2SchemaMeta()
        {
            return new SchemaMeta
            {
                TypeName = "UnityEngine.Vector2",
                Fields = new Dictionary<uint, string> { { 1u, "x" }, { 2u, "y" } }
            };
        }

        public static void WriteVector3Fields(OmniBufEncoder encoder, Vector3 value)
        {
            if (encoder == null) throw new ArgumentNullException(nameof(encoder));
            encoder.WriteFloat32FieldTag1(TagF1Float32, value.x);
            encoder.WriteFloat32FieldTag1(TagF2Float32, value.y);
            encoder.WriteFloat32FieldTag1(TagF3Float32, value.z);
        }

        public static void WriteVector3Field(OmniBufEncoder encoder, uint fieldNum, Vector3 value)
        {
            if (encoder == null) throw new ArgumentNullException(nameof(encoder));
            encoder.BeginSubMsgField(fieldNum);
            WriteVector3Fields(encoder, value);
            encoder.EndSubMsg();
        }

        public static void WriteVector3Element(OmniBufEncoder encoder, Vector3 value)
        {
            if (encoder == null) throw new ArgumentNullException(nameof(encoder));
            encoder.BeginContainer();
            WriteVector3Fields(encoder, value);
            encoder.EndContainer();
        }

        public static Vector3 ReadVector3(ReadOnlySpan<byte> data, int depth = 0, UnmarshalOptions options = default) =>
            ReadVector3(data, default, depth, options);

        public static Vector3 ReadVector3(ReadOnlySpan<byte> data, Vector3 initial, int depth = 0, UnmarshalOptions options = default)
        {
            if (depth == 0) options.ValidateMessageLength(data.Length);
            if (depth > options.MaxNestingDepth) OmniBufDecoder.ThrowMaxDepthExceeded(depth, options.MaxNestingDepth);
            float x = initial.x;
            float y = initial.y;
            float z = initial.z;
            int pos = 0;
            while (pos < data.Length)
            {
                (uint fnum, OmniBufWireType wt) = OmniBufDecoder.ReadTag(data, ref pos);
                if (fnum == 0) { SchemaMeta.ValidateField0(data, ref pos, wt, depth, options); continue; }
                if (fnum == 1 && wt == OmniBufWireType.Float32) x = OmniBufConstants.UInt32BitsToSingle(OmniBufDecoder.ReadFixed32(data, ref pos));
                else if (fnum == 2 && wt == OmniBufWireType.Float32) y = OmniBufConstants.UInt32BitsToSingle(OmniBufDecoder.ReadFixed32(data, ref pos));
                else if (fnum == 3 && wt == OmniBufWireType.Float32) z = OmniBufConstants.UInt32BitsToSingle(OmniBufDecoder.ReadFixed32(data, ref pos));
                else OmniBufDecoder.ValidateValue(data, ref pos, wt, depth, options);
            }

            return new Vector3(x, y, z);
        }

        public static SchemaMeta BuildVector3SchemaMeta()
        {
            return new SchemaMeta
            {
                TypeName = "UnityEngine.Vector3",
                Fields = new Dictionary<uint, string> { { 1u, "x" }, { 2u, "y" }, { 3u, "z" } }
            };
        }

        public static void WriteVector4Fields(OmniBufEncoder encoder, Vector4 value)
        {
            if (encoder == null) throw new ArgumentNullException(nameof(encoder));
            encoder.WriteFloat32FieldTag1(TagF1Float32, value.x);
            encoder.WriteFloat32FieldTag1(TagF2Float32, value.y);
            encoder.WriteFloat32FieldTag1(TagF3Float32, value.z);
            encoder.WriteFloat32FieldTag1(TagF4Float32, value.w);
        }

        public static void WriteVector4Field(OmniBufEncoder encoder, uint fieldNum, Vector4 value)
        {
            if (encoder == null) throw new ArgumentNullException(nameof(encoder));
            encoder.BeginSubMsgField(fieldNum);
            WriteVector4Fields(encoder, value);
            encoder.EndSubMsg();
        }

        public static void WriteVector4Element(OmniBufEncoder encoder, Vector4 value)
        {
            if (encoder == null) throw new ArgumentNullException(nameof(encoder));
            encoder.BeginContainer();
            WriteVector4Fields(encoder, value);
            encoder.EndContainer();
        }

        public static Vector4 ReadVector4(ReadOnlySpan<byte> data, int depth = 0, UnmarshalOptions options = default) =>
            ReadVector4(data, default, depth, options);

        public static Vector4 ReadVector4(ReadOnlySpan<byte> data, Vector4 initial, int depth = 0, UnmarshalOptions options = default)
        {
            float x = initial.x, y = initial.y, z = initial.z, w = initial.w;
            ReadFloat4(data, depth, options, ref x, ref y, ref z, ref w);
            return new Vector4(x, y, z, w);
        }

        public static SchemaMeta BuildVector4SchemaMeta()
        {
            return new SchemaMeta
            {
                TypeName = "UnityEngine.Vector4",
                Fields = new Dictionary<uint, string> { { 1u, "x" }, { 2u, "y" }, { 3u, "z" }, { 4u, "w" } }
            };
        }

        public static void WriteQuaternionFields(OmniBufEncoder encoder, Quaternion value)
        {
            if (encoder == null) throw new ArgumentNullException(nameof(encoder));
            encoder.WriteFloat32FieldTag1(TagF1Float32, value.x);
            encoder.WriteFloat32FieldTag1(TagF2Float32, value.y);
            encoder.WriteFloat32FieldTag1(TagF3Float32, value.z);
            encoder.WriteFloat32FieldTag1(TagF4Float32, value.w);
        }

        public static void WriteQuaternionField(OmniBufEncoder encoder, uint fieldNum, Quaternion value)
        {
            if (encoder == null) throw new ArgumentNullException(nameof(encoder));
            encoder.BeginSubMsgField(fieldNum);
            WriteQuaternionFields(encoder, value);
            encoder.EndSubMsg();
        }

        public static void WriteQuaternionElement(OmniBufEncoder encoder, Quaternion value)
        {
            if (encoder == null) throw new ArgumentNullException(nameof(encoder));
            encoder.BeginContainer();
            WriteQuaternionFields(encoder, value);
            encoder.EndContainer();
        }

        public static Quaternion ReadQuaternion(ReadOnlySpan<byte> data, int depth = 0, UnmarshalOptions options = default) =>
            ReadQuaternion(data, default, depth, options);

        public static Quaternion ReadQuaternion(ReadOnlySpan<byte> data, Quaternion initial, int depth = 0, UnmarshalOptions options = default)
        {
            float x = initial.x, y = initial.y, z = initial.z, w = initial.w;
            ReadFloat4(data, depth, options, ref x, ref y, ref z, ref w);
            return new Quaternion(x, y, z, w);
        }

        public static SchemaMeta BuildQuaternionSchemaMeta()
        {
            return new SchemaMeta
            {
                TypeName = "UnityEngine.Quaternion",
                Fields = new Dictionary<uint, string> { { 1u, "x" }, { 2u, "y" }, { 3u, "z" }, { 4u, "w" } }
            };
        }

        public static void WriteColorFields(OmniBufEncoder encoder, Color value)
        {
            if (encoder == null) throw new ArgumentNullException(nameof(encoder));
            encoder.WriteFloat32FieldTag1(TagF1Float32, value.r);
            encoder.WriteFloat32FieldTag1(TagF2Float32, value.g);
            encoder.WriteFloat32FieldTag1(TagF3Float32, value.b);
            encoder.WriteFloat32FieldTag1(TagF4Float32, value.a);
        }

        public static void WriteColorField(OmniBufEncoder encoder, uint fieldNum, Color value)
        {
            if (encoder == null) throw new ArgumentNullException(nameof(encoder));
            encoder.BeginSubMsgField(fieldNum);
            WriteColorFields(encoder, value);
            encoder.EndSubMsg();
        }

        public static void WriteColorElement(OmniBufEncoder encoder, Color value)
        {
            if (encoder == null) throw new ArgumentNullException(nameof(encoder));
            encoder.BeginContainer();
            WriteColorFields(encoder, value);
            encoder.EndContainer();
        }

        public static Color ReadColor(ReadOnlySpan<byte> data, int depth = 0, UnmarshalOptions options = default) =>
            ReadColor(data, default, depth, options);

        public static Color ReadColor(ReadOnlySpan<byte> data, Color initial, int depth = 0, UnmarshalOptions options = default)
        {
            float r = initial.r, g = initial.g, b = initial.b, a = initial.a;
            ReadFloat4(data, depth, options, ref r, ref g, ref b, ref a);
            return new Color(r, g, b, a);
        }

        public static SchemaMeta BuildColorSchemaMeta()
        {
            return new SchemaMeta
            {
                TypeName = "UnityEngine.Color",
                Fields = new Dictionary<uint, string> { { 1u, "r" }, { 2u, "g" }, { 3u, "b" }, { 4u, "a" } }
            };
        }

        public static void WriteColor32Fields(OmniBufEncoder encoder, Color32 value)
        {
            if (encoder == null) throw new ArgumentNullException(nameof(encoder));
            encoder.WriteUintFieldTag1(TagF1Uint, value.r);
            encoder.WriteUintFieldTag1(TagF2Uint, value.g);
            encoder.WriteUintFieldTag1(TagF3Uint, value.b);
            encoder.WriteUintFieldTag1(TagF4Uint, value.a);
        }

        public static void WriteColor32Field(OmniBufEncoder encoder, uint fieldNum, Color32 value)
        {
            if (encoder == null) throw new ArgumentNullException(nameof(encoder));
            encoder.BeginSubMsgField(fieldNum);
            WriteColor32Fields(encoder, value);
            encoder.EndSubMsg();
        }

        public static void WriteColor32Element(OmniBufEncoder encoder, Color32 value)
        {
            if (encoder == null) throw new ArgumentNullException(nameof(encoder));
            encoder.BeginContainer();
            WriteColor32Fields(encoder, value);
            encoder.EndContainer();
        }

        public static Color32 ReadColor32(ReadOnlySpan<byte> data, int depth = 0, UnmarshalOptions options = default) =>
            ReadColor32(data, default, depth, options);

        public static Color32 ReadColor32(ReadOnlySpan<byte> data, Color32 initial, int depth = 0, UnmarshalOptions options = default)
        {
            if (depth == 0) options.ValidateMessageLength(data.Length);
            if (depth > options.MaxNestingDepth) OmniBufDecoder.ThrowMaxDepthExceeded(depth, options.MaxNestingDepth);
            byte r = initial.r, g = initial.g, b = initial.b, a = initial.a;
            int pos = 0;
            while (pos < data.Length)
            {
                (uint fnum, OmniBufWireType wt) = OmniBufDecoder.ReadTag(data, ref pos);
                if (fnum == 0) { SchemaMeta.ValidateField0(data, ref pos, wt, depth, options); continue; }
                if (fnum >= 1 && fnum <= 4 && wt == OmniBufWireType.Uint)
                {
                    ulong v = OmniBufDecoder.ReadVarint(data, ref pos);
                    if (v > byte.MaxValue) throw new OmniBufException("omnibuf: Color32 channel overflow");
                    if (fnum == 1) r = (byte)v;
                    else if (fnum == 2) g = (byte)v;
                    else if (fnum == 3) b = (byte)v;
                    else a = (byte)v;
                }
                else
                {
                    OmniBufDecoder.ValidateValue(data, ref pos, wt, depth, options);
                }
            }

            return new Color32(r, g, b, a);
        }

        public static SchemaMeta BuildColor32SchemaMeta()
        {
            return new SchemaMeta
            {
                TypeName = "UnityEngine.Color32",
                Fields = new Dictionary<uint, string> { { 1u, "r" }, { 2u, "g" }, { 3u, "b" }, { 4u, "a" } }
            };
        }

        public static void WriteBoundsFields(OmniBufEncoder encoder, Bounds value)
        {
            if (encoder == null) throw new ArgumentNullException(nameof(encoder));
            encoder.BeginSubMsgFieldTag1(TagF1SubMsg);
            WriteVector3Fields(encoder, value.center);
            encoder.EndSubMsg();
            encoder.BeginSubMsgFieldTag1(TagF2SubMsg);
            WriteVector3Fields(encoder, value.size);
            encoder.EndSubMsg();
        }

        public static void WriteBoundsField(OmniBufEncoder encoder, uint fieldNum, Bounds value)
        {
            if (encoder == null) throw new ArgumentNullException(nameof(encoder));
            encoder.BeginSubMsgField(fieldNum);
            WriteBoundsFields(encoder, value);
            encoder.EndSubMsg();
        }

        public static void WriteBoundsElement(OmniBufEncoder encoder, Bounds value)
        {
            if (encoder == null) throw new ArgumentNullException(nameof(encoder));
            encoder.BeginContainer();
            WriteBoundsFields(encoder, value);
            encoder.EndContainer();
        }

        public static Bounds ReadBounds(ReadOnlySpan<byte> data, int depth = 0, UnmarshalOptions options = default) =>
            ReadBounds(data, default, depth, options);

        public static Bounds ReadBounds(ReadOnlySpan<byte> data, Bounds initial, int depth = 0, UnmarshalOptions options = default)
        {
            if (depth == 0) options.ValidateMessageLength(data.Length);
            if (depth > options.MaxNestingDepth) OmniBufDecoder.ThrowMaxDepthExceeded(depth, options.MaxNestingDepth);
            Vector3 center = initial.center;
            Vector3 size = initial.size;
            int pos = 0;
            while (pos < data.Length)
            {
                (uint fnum, OmniBufWireType wt) = OmniBufDecoder.ReadTag(data, ref pos);
                if (fnum == 0) { SchemaMeta.ValidateField0(data, ref pos, wt, depth, options); continue; }
                if (fnum == 1 && wt == OmniBufWireType.SubMsg) center = ReadVector3(OmniBufDecoder.ReadLenSlice(data, ref pos, 0), center, depth + 1, options);
                else if (fnum == 2 && wt == OmniBufWireType.SubMsg) size = ReadVector3(OmniBufDecoder.ReadLenSlice(data, ref pos, 0), size, depth + 1, options);
                else OmniBufDecoder.ValidateValue(data, ref pos, wt, depth, options);
            }

            return new Bounds(center, size);
        }

        public static SchemaMeta BuildBoundsSchemaMeta()
        {
            return new SchemaMeta
            {
                TypeName = "UnityEngine.Bounds",
                Fields = new Dictionary<uint, string> { { 1u, "center" }, { 2u, "size" } },
                Children = new Dictionary<uint, SchemaMeta>
                {
                    { 1u, BuildVector3SchemaMeta() },
                    { 2u, BuildVector3SchemaMeta() }
                }
            };
        }

        public static void WriteRectFields(OmniBufEncoder encoder, Rect value)
        {
            if (encoder == null) throw new ArgumentNullException(nameof(encoder));
            encoder.WriteFloat32FieldTag1(TagF1Float32, value.x);
            encoder.WriteFloat32FieldTag1(TagF2Float32, value.y);
            encoder.WriteFloat32FieldTag1(TagF3Float32, value.width);
            encoder.WriteFloat32FieldTag1(TagF4Float32, value.height);
        }

        public static void WriteRectField(OmniBufEncoder encoder, uint fieldNum, Rect value)
        {
            if (encoder == null) throw new ArgumentNullException(nameof(encoder));
            encoder.BeginSubMsgField(fieldNum);
            WriteRectFields(encoder, value);
            encoder.EndSubMsg();
        }

        public static void WriteRectElement(OmniBufEncoder encoder, Rect value)
        {
            if (encoder == null) throw new ArgumentNullException(nameof(encoder));
            encoder.BeginContainer();
            WriteRectFields(encoder, value);
            encoder.EndContainer();
        }

        public static Rect ReadRect(ReadOnlySpan<byte> data, int depth = 0, UnmarshalOptions options = default) =>
            ReadRect(data, default, depth, options);

        public static Rect ReadRect(ReadOnlySpan<byte> data, Rect initial, int depth = 0, UnmarshalOptions options = default)
        {
            float x = initial.x, y = initial.y, w = initial.width, h = initial.height;
            ReadFloat4(data, depth, options, ref x, ref y, ref w, ref h);
            return new Rect(x, y, w, h);
        }

        public static SchemaMeta BuildRectSchemaMeta()
        {
            return new SchemaMeta
            {
                TypeName = "UnityEngine.Rect",
                Fields = new Dictionary<uint, string> { { 1u, "x" }, { 2u, "y" }, { 3u, "width" }, { 4u, "height" } }
            };
        }

        private static void ReadFloat4(
            ReadOnlySpan<byte> data,
            int depth,
            UnmarshalOptions options,
            ref float f1,
            ref float f2,
            ref float f3,
            ref float f4)
        {
            if (depth == 0) options.ValidateMessageLength(data.Length);
            if (depth > options.MaxNestingDepth) OmniBufDecoder.ThrowMaxDepthExceeded(depth, options.MaxNestingDepth);
            int pos = 0;
            while (pos < data.Length)
            {
                (uint fnum, OmniBufWireType wt) = OmniBufDecoder.ReadTag(data, ref pos);
                if (fnum == 0) { SchemaMeta.ValidateField0(data, ref pos, wt, depth, options); continue; }
                if (fnum == 1 && wt == OmniBufWireType.Float32) f1 = OmniBufConstants.UInt32BitsToSingle(OmniBufDecoder.ReadFixed32(data, ref pos));
                else if (fnum == 2 && wt == OmniBufWireType.Float32) f2 = OmniBufConstants.UInt32BitsToSingle(OmniBufDecoder.ReadFixed32(data, ref pos));
                else if (fnum == 3 && wt == OmniBufWireType.Float32) f3 = OmniBufConstants.UInt32BitsToSingle(OmniBufDecoder.ReadFixed32(data, ref pos));
                else if (fnum == 4 && wt == OmniBufWireType.Float32) f4 = OmniBufConstants.UInt32BitsToSingle(OmniBufDecoder.ReadFixed32(data, ref pos));
                else OmniBufDecoder.ValidateValue(data, ref pos, wt, depth, options);
            }
        }
    }
}
#endif
