using ATR.Web.PlatformModel.Types;
using ATR.Web.ServiceModel.Types;

namespace ATR.Web.ServiceModel;

/// <summary><c>GET /api/overview</c>.</summary>
public sealed class GetAtrOverview
{
}

/// <summary>Every report's summary, each of its own latest capture.</summary>
public sealed class GetAtrOverviewResponse
{
    /// <summary>One summary per report, in a fixed order; each states its capture's id, time and ATR version.</summary>
    public required List<AtrReportSummary> Reports { get; set; }
}

public sealed class GetAtrOverviewResponseDTO : IHasResponseStatus
{
    public GetAtrOverviewResponse? Result { get; set; }

    public ResponseStatus? ResponseStatus { get; set; }
}
