using System;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

#if NET8_0_OR_GREATER
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
#endif

namespace OmniBuf;

/// <summary>
/// Hardware SIMD (ARM64 NEON, x86 AVX2/SSE2, cross-platform Vector128 on .NET 8) and 64-bit SWAR
/// (.NET Standard 2.1 / Unity IL2CPP) primitives for ASCII validation, UTF-8/UTF-16 transcoding,
/// canonical bool verification, and 1-byte Prefix-Varint bulk codecs.
/// </summary>
public static unsafe class OmniBufSimd
{
    private const ulong HighBitMask64 = 0x8080_8080_8080_8080UL;
    private const ulong NonBoolMask64 = 0xFEFE_FEFE_FEFE_FEFEUL;
    private const ulong LowBitMask64 = 0x0101_0101_0101_0101UL;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong ReadU64LE(byte* p)
    {
        ulong v = *(ulong*)p;
        return BitConverter.IsLittleEndian ? v : BinaryPrimitives.ReverseEndianness(v);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint ReadU32LE(byte* p)
    {
        uint v = *(uint*)p;
        return BitConverter.IsLittleEndian ? v : BinaryPrimitives.ReverseEndianness(v);
    }

    // -------------------------------------------------------------------------
    // 1. ASCII validation (SIMD on .NET 8, 64-bit SWAR on netstandard2.1)
    // -------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsAsciiSimd(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return true;
        }

        fixed (byte* ptr = &MemoryMarshal.GetReference(data))
        {
            return IsAsciiSimd(ptr, data.Length);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsAsciiSimd(byte* p, int len)
    {
#if NET8_0_OR_GREATER
        if (len >= 16)
        {
            return IsAsciiSimdVector(p, len);
        }
#endif
        return IsAsciiSwar(p, len);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsAsciiSwar(byte* p, int n)
    {
        int i = 0;
        while (i + 32 <= n)
        {
            ulong w = *(ulong*)(p + i) | *(ulong*)(p + i + 8) | *(ulong*)(p + i + 16) | *(ulong*)(p + i + 24);
            if ((w & HighBitMask64) != 0UL)
            {
                return false;
            }

            i += 32;
        }

        while (i + 8 <= n)
        {
            if ((*(ulong*)(p + i) & HighBitMask64) != 0UL)
            {
                return false;
            }

            i += 8;
        }

        if (i < n && n >= 8)
        {
            return (*(ulong*)(p + n - 8) & HighBitMask64) == 0UL;
        }

        if (i + 4 <= n)
        {
            if ((*(uint*)(p + i) & 0x8080_8080u) != 0u)
            {
                return false;
            }

            i += 4;
        }

        for (; i < n; i++)
        {
            if (p[i] >= 0x80)
            {
                return false;
            }
        }

        return true;
    }

#if NET8_0_OR_GREATER
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool IsAsciiSimdVector(byte* p, int n)
    {
        int i = 0;
        if (Avx2.IsSupported && n >= 32)
        {
            while (i + 128 <= n)
            {
                Vector256<byte> v0 = Avx.LoadVector256(p + i);
                Vector256<byte> v1 = Avx.LoadVector256(p + i + 32);
                Vector256<byte> v2 = Avx.LoadVector256(p + i + 64);
                Vector256<byte> v3 = Avx.LoadVector256(p + i + 96);
                Vector256<byte> acc4 = Avx2.Or(Avx2.Or(v0, v1), Avx2.Or(v2, v3));
                if (Avx2.MoveMask(acc4) != 0)
                {
                    return false;
                }

                i += 128;
            }

            Vector256<byte> acc = Vector256<byte>.Zero;
            while (i + 32 <= n)
            {
                acc = Avx2.Or(acc, Avx.LoadVector256(p + i));
                i += 32;
            }

            if (i < n)
            {
                acc = Avx2.Or(acc, Avx.LoadVector256(p + n - 32));
            }

            return Avx2.MoveMask(acc) == 0;
        }

        if (AdvSimd.Arm64.IsSupported)
        {
            while (i + 64 <= n)
            {
                Vector128<byte> a0 = AdvSimd.Or(AdvSimd.LoadVector128(p + i), AdvSimd.LoadVector128(p + i + 16));
                Vector128<byte> a1 = AdvSimd.Or(AdvSimd.LoadVector128(p + i + 32), AdvSimd.LoadVector128(p + i + 48));
                if (AdvSimd.Arm64.MaxAcross(AdvSimd.Or(a0, a1)).ToScalar() >= 0x80)
                {
                    return false;
                }

                i += 64;
            }

            Vector128<byte> acc = Vector128<byte>.Zero;
            while (i + 16 <= n)
            {
                acc = AdvSimd.Or(acc, AdvSimd.LoadVector128(p + i));
                i += 16;
            }

            if (i < n)
            {
                acc = AdvSimd.Or(acc, AdvSimd.LoadVector128(p + n - 16));
            }

            return AdvSimd.Arm64.MaxAcross(acc).ToScalar() < 0x80;
        }

        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<byte> acc = Vector128<byte>.Zero;
            while (i + 64 <= n)
            {
                Vector128<byte> a0 = Vector128.Load(p + i) | Vector128.Load(p + i + 16);
                Vector128<byte> a1 = Vector128.Load(p + i + 32) | Vector128.Load(p + i + 48);
                if (Vector128.LessThanAny((a0 | a1).AsSByte(), Vector128<sbyte>.Zero))
                {
                    return false;
                }

                i += 64;
            }

            while (i + 16 <= n)
            {
                acc |= Vector128.Load(p + i);
                i += 16;
            }

            if (i < n)
            {
                acc |= Vector128.Load(p + n - 16);
            }

            return !Vector128.LessThanAny(acc.AsSByte(), Vector128<sbyte>.Zero);
        }

        return IsAsciiSwar(p, n);
    }
#endif

    // -------------------------------------------------------------------------
    // 2. Canonical Bool array validation ((b & 0xFE) == 0)
    // -------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool AllValidBoolBytesSimd(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return true;
        }

        fixed (byte* ptr = &MemoryMarshal.GetReference(data))
        {
            return AllValidBoolBytesSimd(ptr, data.Length);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool AllValidBoolBytesSimd(byte* p, int n)
    {
#if NET8_0_OR_GREATER
        if (n >= 16)
        {
            return AllValidBoolBytesVector(p, n);
        }
#endif
        return AllValidBoolBytesSwar(p, n);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool AllValidBoolBytesSwar(byte* p, int n)
    {
        int i = 0;
        while (i + 32 <= n)
        {
            ulong w = *(ulong*)(p + i) | *(ulong*)(p + i + 8) | *(ulong*)(p + i + 16) | *(ulong*)(p + i + 24);
            if ((w & NonBoolMask64) != 0UL)
            {
                return false;
            }

            i += 32;
        }

        while (i + 8 <= n)
        {
            if ((*(ulong*)(p + i) & NonBoolMask64) != 0UL)
            {
                return false;
            }

            i += 8;
        }

        if (i < n && n >= 8)
        {
            return (*(ulong*)(p + n - 8) & NonBoolMask64) == 0UL;
        }

        for (; i < n; i++)
        {
            if (p[i] > 1)
            {
                return false;
            }
        }

        return true;
    }

#if NET8_0_OR_GREATER
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool AllValidBoolBytesVector(byte* p, int n)
    {
        int i = 0;
        if (Avx2.IsSupported && n >= 32)
        {
            Vector256<byte> maskFe = Vector256.Create((byte)0xFE);
            while (i + 128 <= n)
            {
                Vector256<byte> a0 = Avx2.Or(Avx.LoadVector256(p + i), Avx.LoadVector256(p + i + 32));
                Vector256<byte> a1 = Avx2.Or(Avx.LoadVector256(p + i + 64), Avx.LoadVector256(p + i + 96));
                if (!Avx.TestZ(Avx2.Or(a0, a1), maskFe))
                {
                    return false;
                }

                i += 128;
            }

            Vector256<byte> acc = Vector256<byte>.Zero;
            while (i + 32 <= n)
            {
                acc = Avx2.Or(acc, Avx.LoadVector256(p + i));
                i += 32;
            }

            if (i < n)
            {
                acc = Avx2.Or(acc, Avx.LoadVector256(p + n - 32));
            }

            return Avx.TestZ(acc, maskFe);
        }

        if (AdvSimd.Arm64.IsSupported)
        {
            while (i + 64 <= n)
            {
                Vector128<byte> a0 = AdvSimd.Or(AdvSimd.LoadVector128(p + i), AdvSimd.LoadVector128(p + i + 16));
                Vector128<byte> a1 = AdvSimd.Or(AdvSimd.LoadVector128(p + i + 32), AdvSimd.LoadVector128(p + i + 48));
                if (AdvSimd.Arm64.MaxAcross(AdvSimd.Or(a0, a1)).ToScalar() > 1)
                {
                    return false;
                }

                i += 64;
            }

            Vector128<byte> acc = Vector128<byte>.Zero;
            while (i + 16 <= n)
            {
                acc = AdvSimd.Or(acc, AdvSimd.LoadVector128(p + i));
                i += 16;
            }

            if (i < n)
            {
                acc = AdvSimd.Or(acc, AdvSimd.LoadVector128(p + n - 16));
            }

            return AdvSimd.Arm64.MaxAcross(acc).ToScalar() <= 1;
        }

        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<byte> maskFe = Vector128.Create((byte)0xFE);
            Vector128<byte> acc = Vector128<byte>.Zero;
            while (i + 16 <= n)
            {
                acc |= Vector128.Load(p + i);
                i += 16;
            }

            if (i < n)
            {
                acc |= Vector128.Load(p + n - 16);
            }

            return (acc & maskFe) == Vector128<byte>.Zero;
        }

        return AllValidBoolBytesSwar(p, n);
    }
#endif

    // -------------------------------------------------------------------------
    // 3. Bulk 1-byte Prefix-Varint validation, decode, and encode
    // -------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Validate1ByteVarintsSimd(ReadOnlySpan<byte> data, int maxCount)
    {
        int limit = data.Length < maxCount ? data.Length : maxCount;
        if (limit < 8)
        {
            return 0;
        }

        fixed (byte* ptr = &MemoryMarshal.GetReference(data))
        {
            return Validate1ByteVarintsSimd(ptr, limit);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Validate1ByteVarintsSimd(byte* p, int limit)
    {
        int i = 0;
#if NET8_0_OR_GREATER
        if (AdvSimd.Arm64.IsSupported && limit >= 16)
        {
            Vector128<byte> v01 = Vector128.Create((byte)1);
            while (i + 64 <= limit)
            {
                Vector128<byte> a0 = AdvSimd.And(AdvSimd.LoadVector128(p + i), AdvSimd.LoadVector128(p + i + 16));
                Vector128<byte> a1 = AdvSimd.And(AdvSimd.LoadVector128(p + i + 32), AdvSimd.LoadVector128(p + i + 48));
                if (AdvSimd.Arm64.MinAcross(AdvSimd.And(AdvSimd.And(a0, a1), v01)).ToScalar() == 0)
                {
                    break;
                }

                i += 64;
            }

            while (i + 16 <= limit)
            {
                if (AdvSimd.Arm64.MinAcross(AdvSimd.And(AdvSimd.LoadVector128(p + i), v01)).ToScalar() == 0)
                {
                    break;
                }

                i += 16;
            }
        }
        else if (Avx2.IsSupported && limit >= 32)
        {
            while (i + 32 <= limit)
            {
                Vector256<byte> v = Avx.LoadVector256(p + i);
                if (Avx2.MoveMask(Avx2.ShiftLeftLogical(v.AsUInt16(), 7).AsByte()) != -1)
                {
                    break;
                }

                i += 32;
            }
        }
        else if (Vector128.IsHardwareAccelerated && limit >= 16)
        {
            Vector128<byte> v01 = Vector128.Create((byte)1);
            while (i + 16 <= limit)
            {
                if ((Vector128.Load(p + i) & v01) != v01)
                {
                    break;
                }

                i += 16;
            }
        }
#endif
        while (i + 8 <= limit)
        {
            if ((*(ulong*)(p + i) & LowBitMask64) != LowBitMask64)
            {
                break;
            }

            i += 8;
        }

        return i;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Decode1ByteVarintsU32Simd(ReadOnlySpan<byte> src, Span<uint> dst)
    {
        int limit = src.Length < dst.Length ? src.Length : dst.Length;
        if (limit < 8)
        {
            return 0;
        }

        fixed (byte* s = &MemoryMarshal.GetReference(src))
        fixed (uint* d = &MemoryMarshal.GetReference(dst))
        {
            return Decode1ByteVarintsU32Simd(s, d, limit);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Decode1ByteVarintsU32Simd(byte* src, uint* dst, int limit)
    {
        int i = 0;
#if NET8_0_OR_GREATER
        if (Vector128.IsHardwareAccelerated && limit >= 16)
        {
            Vector128<byte> v01 = Vector128.Create((byte)1);
            while (i + 16 <= limit)
            {
                Vector128<byte> v = Vector128.Load(src + i);
                if (AdvSimd.Arm64.IsSupported)
                {
                    if (AdvSimd.Arm64.MinAcross(AdvSimd.And(v, v01)).ToScalar() == 0)
                    {
                        break;
                    }
                }
                else if ((v & v01) != v01)
                {
                    break;
                }

                Vector128<byte> u = Vector128.ShiftRightLogical(v, 1);
                (Vector128<ushort> lo16, Vector128<ushort> hi16) = Vector128.Widen(u);
                (Vector128<uint> q0, Vector128<uint> q1) = Vector128.Widen(lo16);
                (Vector128<uint> q2, Vector128<uint> q3) = Vector128.Widen(hi16);
                q0.Store(dst + i);
                q1.Store(dst + i + 4);
                q2.Store(dst + i + 8);
                q3.Store(dst + i + 12);
                i += 16;
            }
        }
#endif
        while (i + 8 <= limit)
        {
            ulong w = ReadU64LE(src + i);
            if ((w & LowBitMask64) != LowBitMask64)
            {
                break;
            }

            dst[i + 0] = (uint)((w >> 1) & 0x7Fu);
            dst[i + 1] = (uint)((w >> 9) & 0x7Fu);
            dst[i + 2] = (uint)((w >> 17) & 0x7Fu);
            dst[i + 3] = (uint)((w >> 25) & 0x7Fu);
            dst[i + 4] = (uint)((w >> 33) & 0x7Fu);
            dst[i + 5] = (uint)((w >> 41) & 0x7Fu);
            dst[i + 6] = (uint)((w >> 49) & 0x7Fu);
            dst[i + 7] = (uint)((w >> 57) & 0x7Fu);
            i += 8;
        }

        return i;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Decode1ByteVarintsI32Simd(ReadOnlySpan<byte> src, Span<int> dst)
    {
        int limit = src.Length < dst.Length ? src.Length : dst.Length;
        if (limit < 8)
        {
            return 0;
        }

        fixed (byte* s = &MemoryMarshal.GetReference(src))
        fixed (int* d = &MemoryMarshal.GetReference(dst))
        {
            return Decode1ByteVarintsI32Simd(s, d, limit);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Decode1ByteVarintsI32Simd(byte* src, int* dst, int limit)
    {
        int i = 0;
#if NET8_0_OR_GREATER
        if (Vector128.IsHardwareAccelerated && limit >= 16)
        {
            Vector128<byte> v01 = Vector128.Create((byte)1);
            while (i + 16 <= limit)
            {
                Vector128<byte> v = Vector128.Load(src + i);
                if (AdvSimd.Arm64.IsSupported)
                {
                    if (AdvSimd.Arm64.MinAcross(AdvSimd.And(v, v01)).ToScalar() == 0)
                    {
                        break;
                    }
                }
                else if ((v & v01) != v01)
                {
                    break;
                }

                Vector128<byte> u = Vector128.ShiftRightLogical(v, 1);
                Vector128<sbyte> mask = Vector128<sbyte>.Zero - (u & v01).AsSByte();
                Vector128<sbyte> s8 = Vector128.ShiftRightLogical(u, 1).AsSByte() ^ mask;
                (Vector128<short> lo16, Vector128<short> hi16) = Vector128.Widen(s8);
                (Vector128<int> q0, Vector128<int> q1) = Vector128.Widen(lo16);
                (Vector128<int> q2, Vector128<int> q3) = Vector128.Widen(hi16);
                q0.Store(dst + i);
                q1.Store(dst + i + 4);
                q2.Store(dst + i + 8);
                q3.Store(dst + i + 12);
                i += 16;
            }
        }
#endif
        while (i + 8 <= limit)
        {
            ulong w = ReadU64LE(src + i);
            if ((w & LowBitMask64) != LowBitMask64)
            {
                break;
            }

            for (int k = 0; k < 8; k++)
            {
                uint u = (uint)((w >> (k * 8 + 1)) & 0x7Fu);
                dst[i + k] = (int)(u >> 1) ^ -(int)(u & 1u);
            }

            i += 8;
        }

        return i;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Encode1ByteVarintsU32Simd(ReadOnlySpan<uint> src, Span<byte> dst)
    {
        int limit = src.Length < dst.Length ? src.Length : dst.Length;
        if (limit < 4)
        {
            return 0;
        }

        fixed (uint* s = &MemoryMarshal.GetReference(src))
        fixed (byte* d = &MemoryMarshal.GetReference(dst))
        {
            return Encode1ByteVarintsU32Simd(s, d, limit);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Encode1ByteVarintsU32Simd(uint* src, byte* dst, int limit)
    {
        int i = 0;
#if NET8_0_OR_GREATER
        if (Vector128.IsHardwareAccelerated && limit >= 16)
        {
            Vector128<uint> max7 = Vector128.Create(127u);
            Vector128<byte> v01 = Vector128.Create((byte)1);
            while (i + 16 <= limit)
            {
                Vector128<uint> q0 = Vector128.Load(src + i);
                Vector128<uint> q1 = Vector128.Load(src + i + 4);
                Vector128<uint> q2 = Vector128.Load(src + i + 8);
                Vector128<uint> q3 = Vector128.Load(src + i + 12);
                if (Vector128.GreaterThanAny(q0 | q1 | q2 | q3, max7))
                {
                    break;
                }

                Vector128<ushort> lo16 = Vector128.Narrow(q0, q1);
                Vector128<ushort> hi16 = Vector128.Narrow(q2, q3);
                Vector128<byte> packed = Vector128.Narrow(lo16, hi16);
                Vector128<byte> encoded = Vector128.ShiftLeft(packed, 1) | v01;
                encoded.Store(dst + i);
                i += 16;
            }
        }
#endif
        while (i + 4 <= limit)
        {
            uint v0 = src[i + 0];
            uint v1 = src[i + 1];
            uint v2 = src[i + 2];
            uint v3 = src[i + 3];
            if (((v0 | v1 | v2 | v3) & ~127u) != 0u)
            {
                break;
            }

            dst[i + 0] = (byte)((v0 << 1) | 1u);
            dst[i + 1] = (byte)((v1 << 1) | 1u);
            dst[i + 2] = (byte)((v2 << 1) | 1u);
            dst[i + 3] = (byte)((v3 << 1) | 1u);
            i += 4;
        }

        return i;
    }

    // -------------------------------------------------------------------------
    // 4. ASCII UTF-16 <-> UTF-8 SIMD / SWAR transcoding
    // -------------------------------------------------------------------------

#if NET8_0_OR_GREATER
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool TryNarrowAsciiRef(ref char src, ref byte dst, int charLen)
    {
        if (Vector128.IsHardwareAccelerated && charLen >= 8)
        {
            if (charLen <= 16)
            {
                ref ushort s = ref Unsafe.As<char, ushort>(ref src);
                Vector128<ushort> v0 = Vector128.LoadUnsafe(ref s);
                Vector128<ushort> v1 = Vector128.LoadUnsafe(ref s, (nuint)(charLen - 8));
                if (Vector128.GreaterThanAny(v0 | v1, Vector128.Create((ushort)0x007F)))
                {
                    return false;
                }

                Vector128<byte> narrowed = Vector128.Narrow(v0, v1);
                narrowed.GetLower().StoreUnsafe(ref dst);
                narrowed.GetUpper().StoreUnsafe(ref dst, (nuint)(charLen - 8));
                return true;
            }

            return TryNarrowAsciiRefLong(ref Unsafe.As<char, ushort>(ref src), ref dst, charLen);
        }

        if (BitConverter.IsLittleEndian && charLen >= 4)
        {
            ref byte sb = ref Unsafe.As<char, byte>(ref src);
            if (charLen <= 8)
            {
                ulong u0 = Unsafe.ReadUnaligned<ulong>(ref sb);
                int tail = charLen - 4;
                ulong u1 = Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref sb, (nuint)tail * 2));
                if (((u0 | u1) & 0xFF80_FF80_FF80_FF80UL) != 0UL)
                {
                    return false;
                }

                dst = (byte)u0;
                Unsafe.Add(ref dst, 1) = (byte)(u0 >> 16);
                Unsafe.Add(ref dst, 2) = (byte)(u0 >> 32);
                Unsafe.Add(ref dst, 3) = (byte)(u0 >> 48);
                Unsafe.Add(ref dst, tail) = (byte)u1;
                Unsafe.Add(ref dst, tail + 1) = (byte)(u1 >> 16);
                Unsafe.Add(ref dst, tail + 2) = (byte)(u1 >> 32);
                Unsafe.Add(ref dst, tail + 3) = (byte)(u1 >> 48);
                return true;
            }

            int i = 0;
            int end4 = charLen - 4;
            while (true)
            {
                ulong u = Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref sb, (nuint)i * 2));
                if ((u & 0xFF80_FF80_FF80_FF80UL) != 0UL)
                {
                    return false;
                }

                Unsafe.Add(ref dst, i) = (byte)u;
                Unsafe.Add(ref dst, i + 1) = (byte)(u >> 16);
                Unsafe.Add(ref dst, i + 2) = (byte)(u >> 32);
                Unsafe.Add(ref dst, i + 3) = (byte)(u >> 48);
                if (i == end4)
                {
                    return true;
                }

                i += 4;
                if (i > end4)
                {
                    i = end4;
                }
            }
        }

        uint orAll = 0;
        for (int i = 0; i < charLen; i++)
        {
            uint c = Unsafe.Add(ref src, i);
            orAll |= c;
            Unsafe.Add(ref dst, i) = (byte)c;
        }

        return (orAll & ~0x7Fu) == 0u;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryNarrowAsciiRefLong(ref ushort s, ref byte dst, int charLen)
    {
        Vector128<ushort> asciiMax = Vector128.Create((ushort)0x007F);
        int i = 0;
        int end32 = charLen - 32;
        while (i <= end32)
        {
            Vector128<ushort> v0 = Vector128.LoadUnsafe(ref s, (nuint)i);
            Vector128<ushort> v1 = Vector128.LoadUnsafe(ref s, (nuint)(i + 8));
            Vector128<ushort> v2 = Vector128.LoadUnsafe(ref s, (nuint)(i + 16));
            Vector128<ushort> v3 = Vector128.LoadUnsafe(ref s, (nuint)(i + 24));
            if (Vector128.GreaterThanAny((v0 | v1) | (v2 | v3), asciiMax))
            {
                return false;
            }

            Vector128.Narrow(v0, v1).StoreUnsafe(ref dst, (nuint)i);
            Vector128.Narrow(v2, v3).StoreUnsafe(ref dst, (nuint)(i + 16));
            i += 32;
        }

        int end16 = charLen - 16;
        if (i <= end16)
        {
            Vector128<ushort> v0 = Vector128.LoadUnsafe(ref s, (nuint)i);
            Vector128<ushort> v1 = Vector128.LoadUnsafe(ref s, (nuint)(i + 8));
            if (Vector128.GreaterThanAny(v0 | v1, asciiMax))
            {
                return false;
            }

            Vector128.Narrow(v0, v1).StoreUnsafe(ref dst, (nuint)i);
            i += 16;
        }

        if (i < charLen)
        {
            Vector128<ushort> v0 = Vector128.LoadUnsafe(ref s, (nuint)end16);
            Vector128<ushort> v1 = Vector128.LoadUnsafe(ref s, (nuint)(end16 + 8));
            if (Vector128.GreaterThanAny(v0 | v1, asciiMax))
            {
                return false;
            }

            Vector128.Narrow(v0, v1).StoreUnsafe(ref dst, (nuint)end16);
        }

        return true;
    }
#endif

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool TryNarrowAscii(char* src, byte* dst, int charLen)
    {
#if NET8_0_OR_GREATER
        if (Vector128.IsHardwareAccelerated && charLen >= 8)
        {
            if (charLen <= 16)
            {
                ushort* s = (ushort*)src;
                Vector128<ushort> v0 = Vector128.Load(s);
                Vector128<ushort> v1 = Vector128.Load(s + charLen - 8);
                if (Vector128.GreaterThanAny(v0 | v1, Vector128.Create((ushort)0x007F)))
                {
                    return false;
                }

                Vector128<byte> narrowed = Vector128.Narrow(v0, v1);
                narrowed.GetLower().Store(dst);
                narrowed.GetUpper().Store(dst + charLen - 8);
                return true;
            }

            return TryNarrowAsciiVectorLong((ushort*)src, dst, charLen);
        }
#endif
        return TryNarrowAsciiSwar(src, dst, charLen);
    }

#if NET8_0_OR_GREATER
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryNarrowAsciiVectorLong(ushort* s, byte* dst, int charLen)
    {
        Vector128<ushort> asciiMax = Vector128.Create((ushort)0x007F);
        int i = 0;
        int end32 = charLen - 32;
        while (i <= end32)
        {
            Vector128<ushort> v0 = Vector128.Load(s + i);
            Vector128<ushort> v1 = Vector128.Load(s + i + 8);
            Vector128<ushort> v2 = Vector128.Load(s + i + 16);
            Vector128<ushort> v3 = Vector128.Load(s + i + 24);
            if (Vector128.GreaterThanAny((v0 | v1) | (v2 | v3), asciiMax))
            {
                return false;
            }

            Vector128.Narrow(v0, v1).Store(dst + i);
            Vector128.Narrow(v2, v3).Store(dst + i + 16);
            i += 32;
        }

        int end16 = charLen - 16;
        if (i <= end16)
        {
            Vector128<ushort> v0 = Vector128.Load(s + i);
            Vector128<ushort> v1 = Vector128.Load(s + i + 8);
            if (Vector128.GreaterThanAny(v0 | v1, asciiMax))
            {
                return false;
            }

            Vector128.Narrow(v0, v1).Store(dst + i);
            i += 16;
        }

        if (i < charLen)
        {
            Vector128<ushort> v0 = Vector128.Load(s + end16);
            Vector128<ushort> v1 = Vector128.Load(s + end16 + 8);
            if (Vector128.GreaterThanAny(v0 | v1, asciiMax))
            {
                return false;
            }

            Vector128.Narrow(v0, v1).Store(dst + end16);
        }

        return true;
    }
#endif

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryNarrowAsciiSwar(char* src, byte* dst, int charLen)
    {
        int i = 0;
        if (BitConverter.IsLittleEndian)
        {
            while (i + 4 <= charLen)
            {
                ulong u = *(ulong*)(src + i);
                if ((u & 0xFF80_FF80_FF80_FF80UL) != 0UL)
                {
                    return false;
                }

                dst[i + 0] = (byte)u;
                dst[i + 1] = (byte)(u >> 16);
                dst[i + 2] = (byte)(u >> 32);
                dst[i + 3] = (byte)(u >> 48);
                i += 4;
            }
        }

        uint orAll = 0;
        for (; i < charLen; i++)
        {
            uint c = src[i];
            orAll |= c;
            dst[i] = (byte)c;
        }

        return (orAll & ~0x7Fu) == 0u;
    }

#if NET8_0_OR_GREATER
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static string DecodeUtf8StrictPinned(byte* ptr, int len)
    {
        if (len == 0)
        {
            return string.Empty;
        }

        if (len <= 512)
        {
            return DecodeUtf8StrictPinnedShort(ptr, len);
        }

        if (IsAsciiSimd(ptr, len))
        {
            return System.Text.Encoding.Latin1.GetString(ptr, len);
        }

        return OmniBufConstants.DecodeUtf8StrictFallback(new ReadOnlySpan<byte>(ptr, len));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static string DecodeUtf8StrictPinnedShort(byte* ptr, int len)
    {
        bool ok = true;
        string s = string.Create(len, ((nint)ptr, (nint)(&ok)), static (dst, state) =>
        {
            if (!TryWidenAsciiFastRef((byte*)state.Item1, ref MemoryMarshal.GetReference(dst), dst.Length))
            {
                *(bool*)state.Item2 = false;
            }
        });
        return ok ? s : OmniBufConstants.DecodeUtf8StrictFallback(new ReadOnlySpan<byte>(ptr, len));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryWidenAsciiFastRef(byte* src, ref char dst, int len)
    {
        ref ushort d = ref Unsafe.As<char, ushort>(ref dst);
        if (Vector128.IsHardwareAccelerated && len >= 16)
        {
            int i = 0;
            int end16 = len - 16;
            while (true)
            {
                Vector128<byte> v = Vector128.Load(src + i);
                if (Vector128.LessThanAny(v.AsSByte(), Vector128<sbyte>.Zero))
                {
                    return false;
                }

                (Vector128<ushort> lo, Vector128<ushort> hi) = Vector128.Widen(v);
                lo.StoreUnsafe(ref d, (nuint)i);
                hi.StoreUnsafe(ref d, (nuint)(i + 8));
                if (i == end16)
                {
                    return true;
                }

                i += 16;
                if (i > end16)
                {
                    i = end16;
                }
            }
        }

        if (Vector128.IsHardwareAccelerated && len >= 8)
        {
            ulong lo64 = *(ulong*)src;
            ulong hi64 = *(ulong*)(src + len - 8);
            if (((lo64 | hi64) & 0x8080_8080_8080_8080UL) != 0UL)
            {
                return false;
            }

            Vector128<byte> v0 = Vector128.CreateScalarUnsafe(lo64).AsByte();
            Vector128<byte> v1 = Vector128.CreateScalarUnsafe(hi64).AsByte();
            Vector128.WidenLower(v0).StoreUnsafe(ref d, 0);
            Vector128.WidenLower(v1).StoreUnsafe(ref d, (nuint)(len - 8));
            return true;
        }

        if (len >= 4 && len <= 8)
        {
            uint u0 = ReadU32LE(src);
            uint u1 = ReadU32LE(src + len - 4);
            if (((u0 | u1) & 0x8080_8080u) != 0u)
            {
                return false;
            }

            Unsafe.Add(ref d, 0) = (byte)u0;
            Unsafe.Add(ref d, 1) = (byte)(u0 >> 8);
            Unsafe.Add(ref d, 2) = (byte)(u0 >> 16);
            Unsafe.Add(ref d, 3) = (byte)(u0 >> 24);
            int tail = len - 4;
            Unsafe.Add(ref d, tail + 0) = (byte)u1;
            Unsafe.Add(ref d, tail + 1) = (byte)(u1 >> 8);
            Unsafe.Add(ref d, tail + 2) = (byte)(u1 >> 16);
            Unsafe.Add(ref d, tail + 3) = (byte)(u1 >> 24);
            return true;
        }

        uint orAll = 0;
        for (int i = 0; i < len; i++)
        {
            byte b = src[i];
            orAll |= b;
            Unsafe.Add(ref d, i) = b;
        }

        return (orAll & 0x80u) == 0u;
    }
#endif
}
