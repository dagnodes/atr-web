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
    /// <summary><c>GET /api/overview</c>: every report's summary, each of its own latest capture.</summary>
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
        var readings = await reader.ReadAllCurrentAsync(cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();
        return TypedResults.Ok(new GetAtrOverviewResponseDTO
        {
            Result = new GetAtrOverviewResponse
            {
                Reports = readings
                    .Select(reading => ReportMapping.ToSummary(reading, now, options.Value.StaleAfter))
                    .ToList(),
            },
        });
    }
}
