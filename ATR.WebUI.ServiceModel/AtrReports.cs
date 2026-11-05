using ATR.WebUI.ServiceModel.Types;

namespace ATR.WebUI.ServiceModel;

/// <summary><c>GET /api/reports</c>.</summary>
public sealed class ListAtrReports
{
}

public sealed class ListAtrReportsResponse
{
    public string? SnapshotId { get; set; }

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

    /// <summary>0 or more.</summary>
    public int Skip { get; set; }

    /// <summary>1 to 100.</summary>
    public int Take { get; set; } = 50;

    /// <summary>Only records of this severity, after an unknown severity folds to attention.</summary>
    public AtrSeverity? Severity { get; set; }
}

public sealed class QueryAtrReportRecordsResponse
{
    public string? SnapshotId { get; set; }

    public required AtrReportSummary Report { get; set; }

    /// <summary>The page, in stream order.</summary>
    public required List<AtrRecordInfo> Items { get; set; }

    /// <summary>Records after the severity filter, before paging.</summary>
    public int Total { get; set; }

    public int Skip { get; set; }

    public int Take { get; set; }
}

public sealed class QueryAtrReportRecordsResponseDTO : IHasResponseStatus
{
    public QueryAtrReportRecordsResponse? Result { get; set; }

    public ResponseStatus? ResponseStatus { get; set; }
}
