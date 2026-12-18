using ATR.Web.PlatformModel.Types;
using ATR.Web.ServiceModel.Types;

namespace ATR.Web.ServiceModel;

/// <summary><c>GET /api/reports</c>.</summary>
public sealed class ListAtrReports
{
}

public sealed class ListAtrReportsResponse
{
    /// <summary>The summaries of the overview, each of its report's own latest capture.</summary>
    public required List<AtrReportSummary> Items { get; set; }
}

public sealed class ListAtrReportsResponseDTO : IHasResponseStatus
{
    public ListAtrReportsResponse? Result { get; set; }

    public ResponseStatus? ResponseStatus { get; set; }
}

/// <summary><c>GET /api/reports/{report}</c>.</summary>
public sealed class GetAtrReport
{
    /// <summary>A report identifier: <c>layout</c>, <c>post-upgrade</c>, <c>assets</c>, <c>status</c>, <c>audit</c>.</summary>
    public required string Report { get; set; }
}

public sealed class GetAtrReportResponse
{
    public required AtrReportDetail Report { get; set; }
}

public sealed class GetAtrReportResponseDTO : IHasResponseStatus
{
    public GetAtrReportResponse? Result { get; set; }

    public ResponseStatus? ResponseStatus { get; set; }
}

/// <summary><c>GET /api/reports/{report}/records</c>, for a report of kind <c>records</c>.</summary>
public sealed class QueryAtrReportRecords
{
    public required string Report { get; set; }

    /// <summary>Records per page, 1 to 100.</summary>
    public int Limit { get; set; } = 50;

    /// <summary>The <c>nextCursor</c> of the previous page; absent for the first page. Opaque.</summary>
    public string? Cursor { get; set; }

    /// <summary>Only records of this severity, after an unknown severity folds to attention.</summary>
    public AtrRecordSeverity? Severity { get; set; }

    /// <summary>The <c>snapshotId</c> of this report as the service returned it: the first page is read from that
    /// capture of the report, so the page describes the same capture as that report. Absent: the report's latest
    /// capture.</summary>
    public string? Snapshot { get; set; }
}

public sealed class QueryAtrReportRecordsResponse
{
    /// <summary>The report as the page's capture has it; its <c>snapshotId</c> is the capture every page of one walk
    /// reads, since a cursor never moves to another capture.</summary>
    public required AtrReportSummary Report { get; set; }

    /// <summary>The page, in stream order.</summary>
    public required List<AtrRecord> Items { get; set; }

    public required int Limit { get; set; }

    /// <summary>True when records follow this page; <see cref="NextCursor"/> is then set.</summary>
    public required bool HasMore { get; set; }

    /// <summary>Passed as <c>cursor</c> to read the next page.</summary>
    public string? NextCursor { get; set; }
}

public sealed class QueryAtrReportRecordsResponseDTO : IHasResponseStatus
{
    public QueryAtrReportRecordsResponse? Result { get; set; }

    public ResponseStatus? ResponseStatus { get; set; }
}
