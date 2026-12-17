namespace DagNodes.ATR.Contracts.Records;

/// <summary>The exit status of a command that prints a record stream.</summary>
public static class RecordExit
{
    /// <summary>Returns the exit a producer reports for these severities (<c>ai-tools-records(5)</c>, SEVERITY AND
    /// EXIT STATUS): 5 when any is unreadable, else 4 when any is attention, else 0.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A value is none of the four severities. Every value is read,
    /// so the answer does not depend on where such a value stands.</exception>
    public static int Fold(IEnumerable<RecordSeverity> severities)
    {
        ArgumentNullException.ThrowIfNull(severities);
        var status = 0;
        foreach (var severity in severities)
        {
            switch (severity)
            {
                case RecordSeverity.Unreadable:
                    status = 5;
                    break;
                case RecordSeverity.Attention:
                    status = Math.Max(status, 4);
                    break;
                case RecordSeverity.Ok or RecordSeverity.Info:
                    break;
                default:
                    // Without this a value outside the enum would fold as a clean row.
                    throw new ArgumentOutOfRangeException(nameof(severities), severity, "Not a severity of a record.");
            }
        }

        return status;
    }
}
