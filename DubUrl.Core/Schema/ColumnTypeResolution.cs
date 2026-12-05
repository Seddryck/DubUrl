namespace DubUrl.Querying.Dialects;

/// <summary>The SQL type specification and the effective string-length enforcement for that same type.</summary>
public sealed record ColumnTypeResolution(string SqlType, StringLengthEnforcement StringLength);
