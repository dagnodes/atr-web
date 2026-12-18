using ATR.Web.Platform.Endpoints;
using ATR.Web.Platform.Errors;
using ATR.Web.PlatformModel.Types;
using ATR.Web.ServiceInterface.Records;
using ATR.Web.ServiceModel.Types;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace ATR.Web.Tests;

#pragma warning disable CA1034, CA1515 // public so OpenAPI describes them; a probe has no other caller
public sealed class GetProbe
{
    public int Take { get; set; }
}

public sealed class GetProbeResponse
{
    public required AtrReportSummary Summary { get; set; }

    public AtrRecord? Record { get; set; }
}

public sealed class GetProbeResponseDTO : IHasResponseStatus
{
    public GetProbeResponse? Result { get; set; }

    public ResponseStatus? ResponseStatus { get; set; }
}
#pragma warning restore CA1034, CA1515

/// <summary>Endpoints under <c>/api/probe</c> that drive each path of the error pipeline.</summary>
internal static class Probe
{
    public const string LeakedPath = "/var/lib/atr-web/snapshots/reports/layout/secret";

    public static void Map(WebApplication app)
    {
        var probe = app.MapGroup("/api/probe");
        probe.MapGet("/ok", Ok<GetProbeResponseDTO> () => TypedResults.Ok(new GetProbeResponseDTO
        {
            Result = new GetProbeResponse
            {
                Summary = new AtrReportSummary
                {
                    Name = "post-upgrade",
                    Kind = AtrReportKind.Records,
                    Verdict = AtrReportVerdict.NotCollected,
                    Stale = false,
                },
            },
        })).ProducesEnvelope<GetProbeResponseDTO>().WithName("GetProbe");
        probe.MapGet("/throw", IResult () => throw new InvalidOperationException("bug at " + LeakedPath))
            .ProducesEnvelope<GetProbeResponseDTO>().WithName("GetProbeThrow");
        probe.MapGet("/unavailable", IResult () =>
                throw new SnapshotUnavailableException(new DirectoryNotFoundException(LeakedPath)))
            .ProducesEnvelope<GetProbeResponseDTO>().WithName("GetProbeUnavailable");
        probe.MapGet("/validation", () => EnvelopeErrorResult.Validation(
            [new ResponseError { ErrorCode = "OutOfRange", FieldName = "take", Message = "take is 1 to 100." }]))
            .ProducesEnvelope<GetProbeResponseDTO>().WithName("GetProbeValidation");
        probe.MapGet("/missing", () => EnvelopeErrorResult.NotFound("No report is named that."))
            .ProducesEnvelope<GetProbeResponseDTO>().WithName("GetProbeMissing");
        probe.MapGet("/bind", (int take) => TypedResults.Ok(new GetProbeResponseDTO()))
            .ProducesEnvelope<GetProbeResponseDTO>().WithName("GetProbeBind");
    }
}
