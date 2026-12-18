namespace ATR.Web.ServiceModel.Types;

/// <summary>One row of a record stream (<c>ai-tools-records(5)</c>, COLUMNS).</summary>
public sealed class AtrRecord
{
    public required DateTimeOffset ObservedAt { get; set; }

    /// <summary>Absent unless the row is an event.</summary>
    public DateTimeOffset? OccurredAt { get; set; }

    /// <summary>The message code, as <c>ai-tools-messages(7)</c> lists it.</summary>
    public required string Code { get; set; }

    public required string RecordId { get; set; }

    public required AtrRecordSeverity Severity
    {
        get;
        set => field = value != default && Enum.IsDefined(value)
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "Not a member of AtrRecordSeverity.");
    }

    /// <summary>The token as written, present only when it is not one of <see cref="AtrRecordSeverity"/>.</summary>
    public string? SeverityRaw { get; set; }

    public required string Finding { get; set; }

    public required string SubjectType { get; set; }

    /// <summary>Absent for a host-wide row.</summary>
    public AtrRawText? Operator { get; set; }

    /// <summary>The item's components; empty when the row has no item.</summary>
    public required List<AtrRawText> Item { get; set; }

    public required AtrRawText Subject { get; set; }

    /// <summary>Prose for a person; its wording changes between ATR releases.</summary>
    public required string Detail { get; set; }
}
