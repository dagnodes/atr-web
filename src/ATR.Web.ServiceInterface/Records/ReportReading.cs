using ATR.Web.ServiceModel.Types;

namespace ATR.Web.ServiceInterface.Records;

/// <summary>
/// One report's capture as <see cref="SnapshotReader"/> read it. <see cref="SnapshotId"/> is null when the report has no
/// published capture; <see cref="CollectedAt"/> and <see cref="AtrVersion"/> come from the capture's <c>meta</c>, so
/// they are null with it when <c>meta</c> is missing. <see cref="Records"/> is set for a records report whose stream
/// parsed and whose exit was a reading; <see cref="Text"/> for a text report with standard output that was read.
/// </summary>
public sealed record ReportReading(
    ReportDefinition Report,
    string? SnapshotId,
    ReportOutcome Outcome,
    int? ExitCode,
    DateTimeOffset? CollectedAt,
    string? AtrVersion,
    IReadOnlyList<AtrRecord>? Records,
    string? Text,
    string? Stderr,
    string? Command);
