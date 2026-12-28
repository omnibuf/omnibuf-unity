using System;

namespace OmniBuf;

/// <summary>
/// Marks a partial C# class, struct, or record for compile-time OmniBuf source generation.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false)]
public sealed class OmniBufMessageAttribute : Attribute
{
    public string? TypeName { get; set; }

    /// <summary>
    /// When true, also emits an <c>Opaque&lt;TypeName&gt;</c> view with O(1) header-hop readers and dirty-tracked splicing.
    /// </summary>
    public bool GenerateOpaque { get; set; }
}

/// <summary>
/// Maps a C# property or field to an OmniBuf field number and wire representation.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, Inherited = true)]
public sealed class OmniBufFieldAttribute : Attribute
{
    private OmniBufWireType _wire;
    private OmniBufWireType _keyWire;
    private OmniBufWireType _valueWire;

    public OmniBufFieldAttribute(uint fieldNumber)
    {
        FieldNumber = fieldNumber;
    }

    public uint FieldNumber { get; }

    public string? Name { get; set; }

    public OmniBufWireType Wire
    {
        get => _wire;
        set
        {
            _wire = value;
            HasExplicitWire = true;
        }
    }

    public bool HasExplicitWire { get; private set; }

    public OmniBufWireType KeyWire
    {
        get => _keyWire;
        set
        {
            _keyWire = value;
            HasExplicitKeyWire = true;
        }
    }

    public bool HasExplicitKeyWire { get; private set; }

    public OmniBufWireType ValueWire
    {
        get => _valueWire;
        set
        {
            _valueWire = value;
            HasExplicitValueWire = true;
        }
    }

    public bool HasExplicitValueWire { get; private set; }

    public bool OmitEmpty { get; set; }
}
