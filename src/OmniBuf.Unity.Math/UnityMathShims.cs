#if !UNITY_5_3_OR_NEWER
using System;
using System.Diagnostics.CodeAnalysis;

namespace OmniBuf.Unity.Math;

/// <summary>
/// Standalone headless shim matching UnityEngine.Vector2 for non-Unity test execution.
/// </summary>
[SuppressMessage("Design", "CA1051:Do not declare visible instance fields", Justification = "Matches UnityEngine.Vector2 field layout.")]
[SuppressMessage("Naming", "CA1708:Identifiers should differ by more than case", Justification = "Matches UnityEngine struct field naming.")]
public struct Vector2 : IEquatable<Vector2>
{
    public float x;
    public float y;

    public Vector2(float x, float y)
    {
        this.x = x;
        this.y = y;
    }

    public bool Equals(Vector2 other) => x == other.x && y == other.y;

    public override bool Equals(object? obj) => obj is Vector2 other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(x, y);

    public static bool operator ==(Vector2 left, Vector2 right) => left.Equals(right);

    public static bool operator !=(Vector2 left, Vector2 right) => !left.Equals(right);
}

/// <summary>
/// Standalone headless shim matching UnityEngine.Vector3 for non-Unity test execution.
/// </summary>
[SuppressMessage("Design", "CA1051:Do not declare visible instance fields", Justification = "Matches UnityEngine.Vector3 field layout.")]
public struct Vector3 : IEquatable<Vector3>
{
    public float x;
    public float y;
    public float z;

    public Vector3(float x, float y, float z)
    {
        this.x = x;
        this.y = y;
        this.z = z;
    }

    public bool Equals(Vector3 other) => x == other.x && y == other.y && z == other.z;

    public override bool Equals(object? obj) => obj is Vector3 other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(x, y, z);

    public static bool operator ==(Vector3 left, Vector3 right) => left.Equals(right);

    public static bool operator !=(Vector3 left, Vector3 right) => !left.Equals(right);
}

/// <summary>
/// Standalone headless shim matching UnityEngine.Vector4 for non-Unity test execution.
/// </summary>
[SuppressMessage("Design", "CA1051:Do not declare visible instance fields", Justification = "Matches UnityEngine.Vector4 field layout.")]
public struct Vector4 : IEquatable<Vector4>
{
    public float x;
    public float y;
    public float z;
    public float w;

    public Vector4(float x, float y, float z, float w)
    {
        this.x = x;
        this.y = y;
        this.z = z;
        this.w = w;
    }

    public bool Equals(Vector4 other) => x == other.x && y == other.y && z == other.z && w == other.w;

    public override bool Equals(object? obj) => obj is Vector4 other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(x, y, z, w);

    public static bool operator ==(Vector4 left, Vector4 right) => left.Equals(right);

    public static bool operator !=(Vector4 left, Vector4 right) => !left.Equals(right);
}

/// <summary>
/// Standalone headless shim matching UnityEngine.Quaternion for non-Unity test execution.
/// </summary>
[SuppressMessage("Design", "CA1051:Do not declare visible instance fields", Justification = "Matches UnityEngine.Quaternion field layout.")]
public struct Quaternion : IEquatable<Quaternion>
{
    public float x;
    public float y;
    public float z;
    public float w;

    public Quaternion(float x, float y, float z, float w)
    {
        this.x = x;
        this.y = y;
        this.z = z;
        this.w = w;
    }

    public bool Equals(Quaternion other) => x == other.x && y == other.y && z == other.z && w == other.w;

    public override bool Equals(object? obj) => obj is Quaternion other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(x, y, z, w);

    public static bool operator ==(Quaternion left, Quaternion right) => left.Equals(right);

    public static bool operator !=(Quaternion left, Quaternion right) => !left.Equals(right);
}

/// <summary>
/// Standalone headless shim matching UnityEngine.Color for non-Unity test execution.
/// </summary>
[SuppressMessage("Design", "CA1051:Do not declare visible instance fields", Justification = "Matches UnityEngine.Color field layout.")]
public struct Color : IEquatable<Color>
{
    public float r;
    public float g;
    public float b;
    public float a;

    public Color(float r, float g, float b, float a)
    {
        this.r = r;
        this.g = g;
        this.b = b;
        this.a = a;
    }

    public bool Equals(Color other) => r == other.r && g == other.g && b == other.b && a == other.a;

    public override bool Equals(object? obj) => obj is Color other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(r, g, b, a);

    public static bool operator ==(Color left, Color right) => left.Equals(right);

    public static bool operator !=(Color left, Color right) => !left.Equals(right);
}

/// <summary>
/// Standalone headless shim matching UnityEngine.Color32 for non-Unity test execution.
/// </summary>
[SuppressMessage("Design", "CA1051:Do not declare visible instance fields", Justification = "Matches UnityEngine.Color32 field layout.")]
public struct Color32 : IEquatable<Color32>
{
    public byte r;
    public byte g;
    public byte b;
    public byte a;

    public Color32(byte r, byte g, byte b, byte a)
    {
        this.r = r;
        this.g = g;
        this.b = b;
        this.a = a;
    }

    public bool Equals(Color32 other) => r == other.r && g == other.g && b == other.b && a == other.a;

    public override bool Equals(object? obj) => obj is Color32 other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(r, g, b, a);

    public static bool operator ==(Color32 left, Color32 right) => left.Equals(right);

    public static bool operator !=(Color32 left, Color32 right) => !left.Equals(right);
}

/// <summary>
/// Standalone headless shim matching UnityEngine.Bounds for non-Unity test execution.
/// </summary>
public struct Bounds : IEquatable<Bounds>
{
    private Vector3 _center;
    private Vector3 _extents;

    public Bounds(Vector3 center, Vector3 size)
    {
        _center = center;
        _extents = new Vector3(size.x * 0.5f, size.y * 0.5f, size.z * 0.5f);
    }

    public Vector3 center
    {
        readonly get => _center;
        set => _center = value;
    }

    public Vector3 size
    {
        readonly get => new Vector3(_extents.x * 2f, _extents.y * 2f, _extents.z * 2f);
        set => _extents = new Vector3(value.x * 0.5f, value.y * 0.5f, value.z * 0.5f);
    }

    public Vector3 extents
    {
        readonly get => _extents;
        set => _extents = value;
    }

    public bool Equals(Bounds other) => _center.Equals(other._center) && _extents.Equals(other._extents);

    public override bool Equals(object? obj) => obj is Bounds other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(_center, _extents);

    public static bool operator ==(Bounds left, Bounds right) => left.Equals(right);

    public static bool operator !=(Bounds left, Bounds right) => !left.Equals(right);
}

/// <summary>
/// Standalone headless shim matching UnityEngine.Rect for non-Unity test execution.
/// </summary>
public struct Rect : IEquatable<Rect>
{
    private float _x;
    private float _y;
    private float _width;
    private float _height;

    public Rect(float x, float y, float width, float height)
    {
        _x = x;
        _y = y;
        _width = width;
        _height = height;
    }

    public float x
    {
        readonly get => _x;
        set => _x = value;
    }

    public float y
    {
        readonly get => _y;
        set => _y = value;
    }

    public float width
    {
        readonly get => _width;
        set => _width = value;
    }

    public float height
    {
        readonly get => _height;
        set => _height = value;
    }

    public bool Equals(Rect other) => _x == other._x && _y == other._y && _width == other._width && _height == other._height;

    public override bool Equals(object? obj) => obj is Rect other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(_x, _y, _width, _height);

    public static bool operator ==(Rect left, Rect right) => left.Equals(right);

    public static bool operator !=(Rect left, Rect right) => !left.Equals(right);
}
#endif
