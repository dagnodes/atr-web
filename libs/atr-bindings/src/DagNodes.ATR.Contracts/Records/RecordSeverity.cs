namespace DagNodes.ATR.Contracts.Records;

/// <summary>The severities of <c>ai-tools-records(5)</c>, SEVERITY AND EXIT STATUS. No member is zero:
/// <c>default(RecordSeverity)</c> names none of them, <see cref="Enum.IsDefined{TEnum}(TEnum)"/> is false for it and
/// <see cref="RecordExit.Fold"/> refuses it, so a value that was never assigned does not read as <see cref="Ok"/>.
/// A severity that may be absent is a <c>RecordSeverity?</c>. The numbers are not exit statuses.</summary>
public enum RecordSeverity
{
    Ok = 1,
    Info = 2,
    Attention = 3,
    Unreadable = 4,
}

/// <summary>Reads the <c>severity</c> field of a row <see cref="RecordStream.Read"/> returned.</summary>
public static class RecordSeverities
{
    /// <summary>Reads the severity a token names. The comparison is exact: <c>OK</c> names none. For a token outside
    /// the four <paramref name="severity"/> is zero, which is no member.</summary>
    public static bool TryParse(ReadOnlySpan<byte> token, out RecordSeverity severity)
    {
        severity = token.SequenceEqual("ok"u8) ? RecordSeverity.Ok
            : token.SequenceEqual("info"u8) ? RecordSeverity.Info
            : token.SequenceEqual("attention"u8) ? RecordSeverity.Attention
            : token.SequenceEqual("unreadable"u8) ? RecordSeverity.Unreadable
            : default;
        return severity != default;
    }

    /// <summary>Returns the severity a consumer reads from a row's field: the one its token names, and
    /// <see cref="RecordSeverity.Attention"/> for a token outside the four (SEVERITY AND EXIT STATUS).</summary>
    public static RecordSeverity FromField(ReadOnlySpan<byte> field) =>
        TryParse(field, out var severity) ? severity : RecordSeverity.Attention;
}
