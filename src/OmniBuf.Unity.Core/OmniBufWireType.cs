using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;

#if NET8_0_OR_GREATER
using System.Numerics;
using System.Text.Unicode;
#endif

namespace OmniBuf;

/// <summary>
/// 4-bit self-describing OmniBuf wire types carried in the low nibble of every field tag.
/// </summary>
[SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Wire type names match the OmniBuf wire specification.")]
public enum OmniBufWireType : byte
{
    Uint = 0,
    Sint = 1,
    BoolFalse = 2,
    BoolTrue = 3,
    Fixed32 = 4,
    Fixed64 = 5,
    Sfixed32 = 6,
    Sfixed64 = 7,
    Float32 = 8,
    Float64 = 9,
    String = 10,
    Bytes = 11,
    SubMsg = 12,
    Array = 13,
    Map = 14,
    Extended = 15,
}

/// <summary>
/// Core constants and bit-level wire helpers for OmniBuf.
/// </summary>
public static class OmniBufConstants
{
    public const uint MaxFieldNumber = 536_870_911u; // (1 << 29) - 1
    public const uint ReservedFieldMin = 19_000u;
    public const uint ReservedFieldMax = 19_999u;
    public const int MaxNestingDepth = 32;
    public const byte Field0SubMsgTag = 0x19; // (((0 << 4) | 12) << 1) | 1
    internal const int MaxArrayLength = 0x7FFFFFC7;

    internal static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

#if !NET8_0_OR_GREATER
    private static readonly byte[] DeBruijn64 =
    {
        0, 1, 48, 2, 57, 49, 28, 3,
        61, 58, 50, 42, 38, 29, 17, 4,
        62, 55, 59, 36, 53, 51, 43, 22,
        45, 39, 33, 30, 24, 18, 12, 5,
        63, 47, 56, 27, 60, 41, 37, 16,
        54, 35, 52, 21, 44, 32, 23, 11,
        46, 26, 40, 15, 34, 20, 31, 10,
        25, 14, 19, 9, 13, 8, 7, 6,
    };
#endif

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint SingleToUInt32Bits(float value) =>
#if NET8_0_OR_GREATER
        BitConverter.SingleToUInt32Bits(value);
#else
        unchecked((uint)BitConverter.SingleToInt32Bits(value));
#endif

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float UInt32BitsToSingle(uint bits) =>
#if NET8_0_OR_GREATER
        BitConverter.UInt32BitsToSingle(bits);
#else
        BitConverter.Int32BitsToSingle(unchecked((int)bits));
#endif

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong DoubleToUInt64Bits(double value) =>
#if NET8_0_OR_GREATER
        BitConverter.DoubleToUInt64Bits(value);
#else
        unchecked((ulong)BitConverter.DoubleToInt64Bits(value));
#endif

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double UInt64BitsToDouble(ulong bits) =>
#if NET8_0_OR_GREATER
        BitConverter.UInt64BitsToDouble(bits);
#else
        BitConverter.Int64BitsToDouble(unchecked((long)bits));
#endif

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int TrailingZeroCount(ulong value)
    {
#if NET8_0_OR_GREATER
        return BitOperations.TrailingZeroCount(value);
#else
        if (value == 0UL)
        {
            return 64;
        }

        ulong isolated = value & (0UL - value);
        return DeBruijn64[(isolated * 0x03F79D71B4CB0A89UL) >> 58];
#endif
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong ZigZagEncode64(long n) => (ulong)((n << 1) ^ (n >> 63));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long ZigZagDecode64(ulong u) => (long)(u >> 1) ^ -(long)(u & 1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ZigZagEncode32(int n) => (uint)((n << 1) ^ (n >> 31));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ZigZagDecode32(uint u) => (int)(u >> 1) ^ -(int)(u & 1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsValidContainerElemType(OmniBufWireType wt) =>
        (byte)wt <= (byte)OmniBufWireType.Extended && wt != OmniBufWireType.BoolTrue;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsValidMapKeyType(OmniBufWireType wt) =>
        wt is OmniBufWireType.Uint
            or OmniBufWireType.Sint
            or OmniBufWireType.BoolFalse
            or OmniBufWireType.Fixed32
            or OmniBufWireType.Fixed64
            or OmniBufWireType.Sfixed32
            or OmniBufWireType.Sfixed64
            or OmniBufWireType.String;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int FixedElementWidth(OmniBufWireType wt) => wt switch
    {
        OmniBufWireType.BoolFalse => 1,
        OmniBufWireType.Fixed32 or OmniBufWireType.Sfixed32 or OmniBufWireType.Float32 => 4,
        OmniBufWireType.Fixed64 or OmniBufWireType.Sfixed64 or OmniBufWireType.Float64 => 8,
        _ => 0,
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsUserFieldNumberValid(uint fieldNum) =>
        fieldNum >= 1
        && fieldNum <= MaxFieldNumber
        && (fieldNum < ReservedFieldMin || fieldNum > ReservedFieldMax);

    /// <summary>
    /// Strictly validates RFC 3629 UTF-8 byte sequences (rejecting overlong forms, UTF-16 surrogates, and values above U+10FFFF).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsValidUtf8(ReadOnlySpan<byte> bytes)
    {
#if NET8_0_OR_GREATER
        return Utf8.IsValid(bytes);
#else
        int i = 0;
        int len = bytes.Length;
        while (i < len)
        {
            byte b0 = bytes[i];
            if (b0 <= 0x7F)
            {
                i++;
                continue;
            }

            if (b0 >= 0xC2 && b0 <= 0xDF)
            {
                if (i + 1 >= len)
                {
                    return false;
                }

                byte b1 = bytes[i + 1];
                if ((b1 & 0xC0) != 0x80)
                {
                    return false;
                }

                i += 2;
                continue;
            }

            if (b0 >= 0xE0 && b0 <= 0xEF)
            {
                if (i + 2 >= len)
                {
                    return false;
                }

                byte b1 = bytes[i + 1];
                byte b2 = bytes[i + 2];
                if ((b2 & 0xC0) != 0x80)
                {
                    return false;
                }

                if (b0 == 0xE0)
                {
                    if (b1 < 0xA0 || b1 > 0xBF)
                    {
                        return false;
                    }
                }
                else if (b0 == 0xED)
                {
                    // Reject UTF-16 surrogates U+D800..U+DFFF.
                    if (b1 < 0x80 || b1 > 0x9F)
                    {
                        return false;
                    }
                }
                else if ((b1 & 0xC0) != 0x80)
                {
                    return false;
                }

                i += 3;
                continue;
            }

            if (b0 >= 0xF0 && b0 <= 0xF4)
            {
                if (i + 3 >= len)
                {
                    return false;
                }

                byte b1 = bytes[i + 1];
                byte b2 = bytes[i + 2];
                byte b3 = bytes[i + 3];
                if ((b2 & 0xC0) != 0x80 || (b3 & 0xC0) != 0x80)
                {
                    return false;
                }

                if (b0 == 0xF0)
                {
                    if (b1 < 0x90 || b1 > 0xBF)
                    {
                        return false;
                    }
                }
                else if (b0 == 0xF4)
                {
                    if (b1 < 0x80 || b1 > 0x8F)
                    {
                        return false;
                    }
                }
                else if ((b1 & 0xC0) != 0x80)
                {
                    return false;
                }

                i += 4;
                continue;
            }

            return false;
        }

        return true;
#endif
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static unsafe string DecodeUtf8Strict(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
        {
            return string.Empty;
        }

#if NET8_0_OR_GREATER
        fixed (byte* ptr = &System.Runtime.InteropServices.MemoryMarshal.GetReference(bytes))
        {
            return OmniBufSimd.DecodeUtf8StrictPinned(ptr, bytes.Length);
        }
#else
        if (OmniBufSimd.IsAsciiSimd(bytes))
        {
            return Encoding.ASCII.GetString(bytes);
        }

        return DecodeUtf8StrictFallback(bytes);
#endif
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static string DecodeUtf8StrictFallback(ReadOnlySpan<byte> bytes)
    {
        if (!IsValidUtf8(bytes))
        {
            ThrowInvalidUtf8();
        }

        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException ex)
        {
            throw new OmniBufException("omnibuf: invalid UTF-8 string payload", ex);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidUtf8() =>
        throw new OmniBufException("omnibuf: invalid UTF-8 string payload");

    public static int GetUtf8ByteCountStrict(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return 0;
        }

        try
        {
            return StrictUtf8.GetByteCount(value);
        }
        catch (EncoderFallbackException ex)
        {
            throw new OmniBufException("omnibuf: string contains invalid UTF-16 surrogates", ex);
        }
    }

    public static int EncodeUtf8Strict(ReadOnlySpan<char> chars, Span<byte> destination)
    {
        if (chars.IsEmpty)
        {
            return 0;
        }

        try
        {
            return StrictUtf8.GetBytes(chars, destination);
        }
        catch (EncoderFallbackException ex)
        {
            throw new OmniBufException("omnibuf: string contains invalid UTF-16 surrogates", ex);
        }
    }
}

/// <summary>
/// Compares UTF-16 strings in exact UTF-8 lexicographical byte order (Unicode scalar value order).
/// </summary>
public sealed class Utf8OrdinalStringComparer : IComparer<string>
{
    public static readonly Utf8OrdinalStringComparer Instance = new();

    private Utf8OrdinalStringComparer()
    {
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Compare(string? x, string? y) => CompareStatic(x, y);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int CompareStatic(string? x, string? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }

        if (x is null)
        {
            return -1;
        }

        if (y is null)
        {
            return 1;
        }

        int lenX = x.Length;
        int lenY = y.Length;
        int minLen = lenX < lenY ? lenX : lenY;
        int common = 0;
        while (common < minLen && x[common] == y[common])
        {
            common++;
        }

        if (common == lenX || common == lenY)
        {
            return lenX.CompareTo(lenY);
        }

        if (common > 0 && char.IsHighSurrogate(x[common - 1]))
        {
            common--;
        }

        char cx = x[common];
        char cy = y[common];
        if (cx < 0xD800 || cy < 0xD800)
        {
            return cx.CompareTo(cy);
        }

        int rx = DecodeScalarAt(x, common);
        int ry = DecodeScalarAt(y, common);
        return rx.CompareTo(ry);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int DecodeScalarAt(string s, int index)
    {
        char c = s[index];
        if (char.IsHighSurrogate(c) && index + 1 < s.Length)
        {
            char low = s[index + 1];
            if (char.IsLowSurrogate(low))
            {
                return char.ConvertToUtf32(c, low);
            }
        }

        return c;
    }
}

/// <summary>
/// Reference equality comparer compatible with .NET Standard 2.1 and .NET 8 for cycle detection.
/// </summary>
public sealed class OmniBufReferenceEqualityComparer : IEqualityComparer<object>
{
    public static readonly OmniBufReferenceEqualityComparer Instance = new();

    private OmniBufReferenceEqualityComparer()
    {
    }

    public new bool Equals(object? x, object? y) => ReferenceEquals(x, y);

    public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
}
