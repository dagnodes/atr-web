using ATR.Web.Platform.Endpoints;
using ATR.Web.ServiceInterface.Records;
using ATR.Web.ServiceModel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace ATR.Web.ServiceInterface.Endpoints;

public static class OverviewEndpoints
{
    /// <summary><c>GET /api/overview</c>: the run's metadata and every report's summary.</summary>
    public static IEndpointRouteBuilder MapOverviewEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/overview", GetOverviewAsync)
            .ProducesEnvelope<GetAtrOverviewResponseDTO>()
            .WithTags("Overview")
            .WithName("GetAtrOverview");
        return endpoints;
    }

    private static async Task<Ok<GetAtrOverviewResponseDTO>> GetOverviewAsync(SnapshotReader reader,
        TimeProvider time, IOptions<SnapshotsOptions> options, CancellationToken cancellationToken)
    {
        var snapshot = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();
        return TypedResults.Ok(new GetAtrOverviewResponseDTO
        {
            Result = new GetAtrOverviewResponse
            {
                SnapshotId = snapshot.SnapshotId,
                CollectedAt = snapshot.CollectedAt,
                AtrVersion = snapshot.AtrVersion,
                Reports = snapshot.Reports
                    .Select(reading => ReportMapping.ToSummary(reading, now, options.Value.StaleAfter))
                    .ToList(),
            },
        });
    }
}
