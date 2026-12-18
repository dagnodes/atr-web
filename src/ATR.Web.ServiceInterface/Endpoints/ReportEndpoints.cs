using ATR.Web.Platform.Endpoints;
using ATR.Web.Platform.Errors;
using ATR.Web.Platform.Paging;
using ATR.Web.ServiceInterface.Records;
using ATR.Web.ServiceModel;
using ATR.Web.ServiceModel.Types;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;

namespace ATR.Web.ServiceInterface.Endpoints;

public static class ReportEndpoints
{
    // The message does not repeat the requested name, so a response does not reflect request input.
    private const string UnknownReport = "No report has that name.";
    private const string NotARecordsReport = "This report has no records; read it through /api/reports/{report}.";

    /// <summary><c>GET /api/reports</c>, <c>GET /api/reports/{report}</c> and
    /// <c>GET /api/reports/{report}/records</c>.</summary>
    public static IEndpointRouteBuilder MapReportEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/reports", ListReportsAsync)
            .ProducesEnvelope<ListAtrReportsResponseDTO>()
            .WithTags("Reports")
            .WithName("ListAtrReports");
        endpoints.MapGet("/api/reports/{report}", GetReportAsync)
            .ProducesEnvelope<GetAtrReportResponseDTO>()
            .WithTags("Reports")
            .WithName("GetAtrReport");
        endpoints.MapGet("/api/reports/{report}/records", QueryRecordsAsync)
            .ProducesEnvelope<QueryAtrReportRecordsResponseDTO>()
            .WithTags("Reports")
            .WithName("QueryAtrReportRecords")
            .AddOpenApiOperationTransformer(DescribeRecordParameters);
        return endpoints;
    }

    private static async Task<Ok<ListAtrReportsResponseDTO>> ListReportsAsync(SnapshotReader reader,
        TimeProvider time, IOptions<SnapshotsOptions> options, CancellationToken cancellationToken)
    {
        var readings = await reader.ReadAllCurrentAsync(cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();
        return TypedResults.Ok(new ListAtrReportsResponseDTO
        {
            Result = new ListAtrReportsResponse
            {
                Items = readings
                    .Select(reading => ReportMapping.ToSummary(reading, now, options.Value.StaleAfter))
                    .ToList(),
            },
        });
    }

    private static async Task<Results<Ok<GetAtrReportResponseDTO>, EnvelopeErrorResult>> GetReportAsync(string report,
        SnapshotReader reader, TimeProvider time, IOptions<SnapshotsOptions> options,
        CancellationToken cancellationToken)
    {
        if (!ReportNames.TryFind(report, out var definition))
        {
            return EnvelopeErrorResult.NotFound(UnknownReport);
        }

        var reading = await reader.ReadCurrentAsync(definition, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new GetAtrReportResponseDTO
        {
            Result = new GetAtrReportResponse
            {
                Report = ReportMapping.ToDetail(reading, time.GetUtcNow(), options.Value.StaleAfter),
            },
        });
    }

    /// <summary>
    /// One page of a records report. A cursor reads the report's capture it was issued for, and a first page the
    /// capture <c>snapshot</c> names, or the report's latest capture without it; so a walk, and the report it was
    /// started from, describe one capture when the collector publishes another.
    /// </summary>
    private static async Task<Results<Ok<QueryAtrReportRecordsResponseDTO>, EnvelopeErrorResult>> QueryRecordsAsync(
        string report, string? limit, string? severity, string? cursor, string? snapshot, SnapshotReader reader,
        RecordCursorCodec cursors,
        TimeProvider time, IOptions<SnapshotsOptions> options, CancellationToken cancellationToken)
    {
        if (!ReportNames.TryFind(report, out var definition))
        {
            return EnvelopeErrorResult.NotFound(UnknownReport);
        }

        if (definition.Kind != AtrReportKind.Records)
        {
            return EnvelopeErrorResult.NotFound(NotARecordsReport);
        }

        var (query, errors) = QueryValidation.Validate(report, limit, severity, cursor, snapshot, cursors);
        if (query is null)
        {
            return EnvelopeErrorResult.Validation(errors);
        }

        var reading = query.SnapshotId is { } pinned
            ? await reader.ReadPinnedAsync(definition, pinned, cancellationToken).ConfigureAwait(false)
            : await reader.ReadCurrentAsync(definition, cancellationToken).ConfigureAwait(false);
        var records = (reading.Records ?? [])
            .Where(record => query.Severity is null || record.Severity == query.Severity)
            .ToList();
        var position = query.Position;
        var hasMore = reading.SnapshotId is not null && records.Count - position > query.Limit;
        return TypedResults.Ok(new QueryAtrReportRecordsResponseDTO
        {
            Result = new QueryAtrReportRecordsResponse
            {
                Report = ReportMapping.ToSummary(reading, time.GetUtcNow(), options.Value.StaleAfter),
                Items = records.Skip(position).Take(query.Limit).ToList(),
                Limit = query.Limit,
                HasMore = hasMore,
                NextCursor = hasMore
                    ? cursors.Encode(new RecordCursor(report, reading.SnapshotId!, position + query.Limit,
                        query.Severity))
                    : null,
            },
        });
    }

    /// <summary>The parameters bind as strings so that a bad value is a per-field validation error; the document
    /// states the types the validation accepts, so the generated client sends a number and a severity.</summary>
    private static Task DescribeRecordParameters(OpenApiOperation operation, OpenApiOperationTransformerContext context,
        CancellationToken cancellationToken)
    {
        foreach (var parameter in (operation.Parameters ?? []).OfType<OpenApiParameter>())
        {
            parameter.Schema = parameter.Name switch
            {
                "limit" => PageParameters.LimitSchema(),
                "severity" => new OpenApiSchemaReference(nameof(AtrRecordSeverity), context.Document),
                "cursor" => PageParameters.CursorSchema(),
                "snapshot" => new OpenApiSchema { Type = JsonSchemaType.String, Pattern = SnapshotIds.Pattern },
                _ => parameter.Schema,
            };
        }

        return Task.CompletedTask;
    }
}
