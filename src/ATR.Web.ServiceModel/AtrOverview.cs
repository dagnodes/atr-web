using ATR.Web.PlatformModel.Types;
using ATR.Web.ServiceModel.Types;

namespace ATR.Web.ServiceModel;

/// <summary><c>GET /api/overview</c>.</summary>
public sealed class GetAtrOverview
{
}

/// <summary>Every report's summary in the current snapshot.</summary>
public sealed class GetAtrOverviewResponse
{
    /// <summary>The run directory name, <c>yyyyMMddTHHmmssZ</c>; absent when no run was collected.</summary>
    public string? SnapshotId { get; set; }

    /// <summary>When the run started, UTC.</summary>
    public DateTimeOffset? CollectedAt { get; set; }

    /// <summary>The version line the collector recorded for <c>ai-tools-admin</c>.</summary>
    public string? AtrVersion { get; set; }

    public required List<AtrReportSummary> Reports { get; set; }
}

public sealed class GetAtrOverviewResponseDTO : IHasResponseStatus
{
    public GetAtrOverviewResponse? Result { get; set; }

    public ResponseStatus? ResponseStatus { get; set; }
}
