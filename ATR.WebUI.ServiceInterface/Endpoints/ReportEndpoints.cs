using System.Text.Json.Nodes;
using ATR.WebUI.ServiceInterface.Errors;
using ATR.WebUI.ServiceInterface.Records;
using ATR.WebUI.ServiceModel;
using ATR.WebUI.ServiceModel.Types;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;

namespace ATR.WebUI.ServiceInterface.Endpoints;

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
        var snapshot = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();
        return TypedResults.Ok(new ListAtrReportsResponseDTO
        {
            Result = new ListAtrReportsResponse
            {
                SnapshotId = snapshot.SnapshotId,
                Items = snapshot.Reports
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

        var snapshot = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        var reading = snapshot.Reports.Single(candidate => candidate.Report == definition);
        return TypedResults.Ok(new GetAtrReportResponseDTO
        {
            Result = new GetAtrReportResponse
            {
                Report = ReportMapping.ToDetail(reading, snapshot.SnapshotId, time.GetUtcNow(),
                    options.Value.StaleAfter),
            },
        });
    }

    /// <summary>
    /// One page of a records report. A cursor reads the run it was issued for, and a first page the run
    /// <c>snapshot</c> names, or the run <c>current</c> links to without it; so a walk, and the report it was started
    /// from, describe one run when the collector swaps <c>current</c>.
    /// </summary>
    private static async Task<Results<Ok<QueryAtrReportRecordsResponseDTO>, EnvelopeErrorResult>> QueryRecordsAsync(
        string report, string? limit, string? severity, string? cursor, string? snapshot, SnapshotReader reader,
        CursorSigner signer,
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

        var (query, errors) = QueryValidation.Validate(report, limit, severity, cursor, snapshot, signer);
        if (query is null)
        {
            return EnvelopeErrorResult.Validation(errors);
        }

        var run = query.SnapshotId is { } pinned
            ? await reader.ReadPinnedAsync(pinned, cancellationToken).ConfigureAwait(false)
            : await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        var reading = run.Reports.Single(candidate => candidate.Report == definition);
        var records = (reading.Records ?? [])
            .Where(record => query.Severity is null || record.Severity == query.Severity)
            .ToList();
        var position = query.Position;
        var hasMore = run.SnapshotId is not null && records.Count - position > query.Limit;
        return TypedResults.Ok(new QueryAtrReportRecordsResponseDTO
        {
            Result = new QueryAtrReportRecordsResponse
            {
                SnapshotId = run.SnapshotId,
                Report = ReportMapping.ToSummary(reading, time.GetUtcNow(), options.Value.StaleAfter),
                Items = records.Skip(position).Take(query.Limit).ToList(),
                Limit = query.Limit,
                HasMore = hasMore,
                NextCursor = hasMore
                    ? signer.Encode(new RecordCursor(report, run.SnapshotId!, position + query.Limit,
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
                "limit" => new OpenApiSchema
                {
                    Type = JsonSchemaType.Integer,
                    Format = "int32",
                    Minimum = "1",
                    Maximum = QueryValidation.MaxLimit.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Default = JsonValue.Create(QueryValidation.DefaultLimit),
                },
                "severity" => new OpenApiSchemaReference(nameof(AtrSeverity), context.Document),
                "cursor" => new OpenApiSchema { Type = JsonSchemaType.String, MaxLength = CursorSigner.MaxLength },
                "snapshot" => new OpenApiSchema { Type = JsonSchemaType.String, Pattern = "^[0-9]{8}T[0-9]{6}Z$" },
                _ => parameter.Schema,
            };
        }

        return Task.CompletedTask;
    }
}
