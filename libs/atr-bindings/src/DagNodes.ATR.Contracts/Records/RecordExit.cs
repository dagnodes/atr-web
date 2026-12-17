namespace DagNodes.ATR.Contracts.Records;

/// <summary>The exit status of a command that prints a record stream.</summary>
public static class RecordExit
{
    /// <summary>Returns the exit a producer reports for these severities (<c>ai-tools-records(5)</c>, SEVERITY AND
    /// EXIT STATUS): 5 when any is unreadable, else 4 when any is attention, else 0.</summary>
    public static int Fold(IEnumerable<RecordSeverity> severities)
    {
        ArgumentNullException.ThrowIfNull(severities);
        var status = 0;
        foreach (var severity in severities)
        {
            if (severity == RecordSeverity.Unreadable)
            {
                return 5;
            }

            if (severity == RecordSeverity.Attention)
            {
                status = 4;
            }
        }

        return status;
    }
}
