using ATR.WebUI.ServiceModel.Types;

namespace ATR.WebUI.ServiceInterface.Records;

/// <summary>One run directory as <see cref="SnapshotReader"/> read it, with a reading for every report in
/// <see cref="ReportNames.All"/> order. <see cref="SnapshotId"/> is null when no run has been collected.</summary>
public sealed record Snapshot(
    string? SnapshotId,
    DateTimeOffset? CollectedAt,
    string? AtrVersion,
    IReadOnlyList<ReportReading> Reports);

/// <summary>One report of a run. <see cref="Records"/> is set for a records report whose stream parsed and whose exit
/// was a reading; <see cref="Text"/> for a text report with standard output.</summary>
public sealed record ReportReading(
    ReportDefinition Report,
    ReportOutcome Outcome,
    int? ExitCode,
    DateTimeOffset? CollectedAt,
    IReadOnlyList<AtrRecordInfo>? Records,
    string? Text,
    string? Stderr,
    string? Command);
