namespace DubUrl.Querying.Dialects;

/// <summary>How the resolved storage type handles a string-length dimension.</summary>
public enum StringLengthEnforcementKind
{
    /// <summary>The provider cannot report a guarantee, including for unsupported types.</summary>
    Unknown,
    /// <summary>The resolved type guarantees a maximum length.</summary>
    Enforced,
    /// <summary>The resolved type is unbounded with respect to the column length dimension.</summary>
    Unbounded,
    /// <summary>A length was declared but the resolved type does not enforce it.</summary>
    DeclaredButUnenforced,
}

/// <summary>The unit in which a provider measures string length.</summary>
public enum StringLengthUnit
{
    Unknown,
    Characters,
    Utf16CodeUnits,
    Bytes,
}

/// <summary>A provider's report about the length of values stored in the resolved column type.</summary>
public sealed record StringLengthEnforcement
{
    public StringLengthEnforcementKind Kind { get; }
    public StringLengthUnit Unit { get; }

    /// <summary>The guaranteed maximum for an enforced type or the declared length for an unenforced type.</summary>
    public long? Length { get; }

    public static StringLengthEnforcement Unknown { get; } = new(StringLengthEnforcementKind.Unknown, null, StringLengthUnit.Unknown);
    public static StringLengthEnforcement Unbounded { get; } = new(StringLengthEnforcementKind.Unbounded, null, StringLengthUnit.Unknown);

    private StringLengthEnforcement(StringLengthEnforcementKind kind, long? length, StringLengthUnit unit)
    {
        Kind = kind;
        Length = length;
        Unit = unit;
    }

    public static StringLengthEnforcement Enforced(long maximum, StringLengthUnit unit)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maximum);
        return new(StringLengthEnforcementKind.Enforced, maximum, unit);
    }

    public static StringLengthEnforcement DeclaredButUnenforced(long length, StringLengthUnit unit)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        return new(StringLengthEnforcementKind.DeclaredButUnenforced, length, unit);
    }

    /// <summary>Whether the resolved storage type guarantees an equal or stricter maximum in the specified unit.</summary>
    /// <remarks>The caller determines whether the check measures length with the same semantics and whether to retain it.</remarks>
    public bool GuaranteesMaximum(long maximum, StringLengthUnit unit)
        => Kind == StringLengthEnforcementKind.Enforced && Unit != StringLengthUnit.Unknown && Unit == unit && Length <= maximum;
}
