using ATR.WebUI.ServiceModel.Types;

namespace ATR.WebUI.ServiceModel;

/// <summary><c>GET /api/reports</c>.</summary>
public sealed class ListReports
{
}

public sealed class ListReportsResponse
{
    public string? SnapshotId { get; set; }

    public required List<ReportSummary> Items { get; set; }
}

public sealed class ListReportsResponseDTO : IHasResponseStatus
{
    public ListReportsResponse? Result { get; set; }

    public ResponseStatus? ResponseStatus { get; set; }
}

/// <summary><c>GET /api/reports/{report}</c>.</summary>
public sealed class GetReport
{
    /// <summary>A report identifier: <c>layout</c>, <c>post-upgrade</c>, <c>assets</c>, <c>status</c>, <c>audit</c>.</summary>
    public required string Report { get; set; }
}

public sealed class GetReportResponse
{
    public required ReportDetail Report { get; set; }
}

public sealed class GetReportResponseDTO : IHasResponseStatus
{
    public GetReportResponse? Result { get; set; }

    public ResponseStatus? ResponseStatus { get; set; }
}

/// <summary><c>GET /api/reports/{report}/records</c>, for a report of kind <c>records</c>.</summary>
public sealed class QueryReportRecords
{
    public required string Report { get; set; }

    /// <summary>0 or more.</summary>
    public int Skip { get; set; }

    /// <summary>1 to 100.</summary>
    public int Take { get; set; } = 50;

    /// <summary>Only records of this severity, after an unknown severity folds to attention.</summary>
    public Severity? Severity { get; set; }
}

public sealed class QueryReportRecordsResponse
{
    public string? SnapshotId { get; set; }

    public required ReportSummary Report { get; set; }

    /// <summary>The page, in stream order.</summary>
    public required List<RecordInfo> Items { get; set; }

    /// <summary>Records after the severity filter, before paging.</summary>
    public int Total { get; set; }

    public int Skip { get; set; }

    public int Take { get; set; }
}

public sealed class QueryReportRecordsResponseDTO : IHasResponseStatus
{
    public QueryReportRecordsResponse? Result { get; set; }

    public ResponseStatus? ResponseStatus { get; set; }
}
