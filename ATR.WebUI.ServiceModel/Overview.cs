using ATR.WebUI.ServiceModel.Types;

namespace ATR.WebUI.ServiceModel;

/// <summary><c>GET /api/overview</c>.</summary>
public sealed class GetOverview
{
}

/// <summary>Every report's summary in the current snapshot.</summary>
public sealed class GetOverviewResponse
{
    /// <summary>The run directory name, <c>yyyyMMddTHHmmssZ</c>; absent when no run was collected.</summary>
    public string? SnapshotId { get; set; }

    /// <summary>When the run started, UTC.</summary>
    public DateTimeOffset? CollectedAt { get; set; }

    /// <summary>The version line the collector recorded for <c>ai-tools-admin</c>.</summary>
    public string? AtrVersion { get; set; }

    public required List<ReportSummary> Reports { get; set; }
}

public sealed class GetOverviewResponseDTO : IHasResponseStatus
{
    public GetOverviewResponse? Result { get; set; }

    public ResponseStatus? ResponseStatus { get; set; }
}
