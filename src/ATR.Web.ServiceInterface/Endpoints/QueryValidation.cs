using ATR.Web.Platform.Errors;
using ATR.Web.Platform.Paging;
using ATR.Web.PlatformModel.Types;
using ATR.Web.ServiceInterface.Records;
using ATR.Web.ServiceModel;
using ATR.Web.ServiceModel.Types;

namespace ATR.Web.ServiceInterface.Endpoints;

/// <summary>A validated <c>/records</c> query: the page size, the severity filter, the id of the report's capture
/// a page is read from (null: the capture <c>current</c> links to) and the position the page starts at.</summary>
internal sealed record RecordQuery(int Limit, AtrRecordSeverity? Severity, string? SnapshotId, int Position);

/// <summary>
/// Validates the query parameters of <c>/api/reports/{report}/records</c>: <c>limit</c> by the paging contract's
/// check (<see cref="PageParameters"/>), and the severity, the snapshot and the cursor's payload here. They bind as
/// strings, so a rejection is reported against its field; nothing is clamped. A parameter given twice binds as the
/// values joined by a comma and is rejected as not an integer, not a severity, not a cursor, or not a snapshot id.
/// </summary>
internal static class QueryValidation
{
    public static (RecordQuery? Query, List<ResponseError> Errors) Validate(string report, string? limit,
        string? severity, string? cursor, string? snapshot, RecordCursorCodec cursors)
    {
        var errors = new List<ResponseError>();

        var pageSize = PageParameters.ReadLimit(limit, errors);

        AtrRecordSeverity? filter = null;
        if (severity is not null)
        {
            if (AtrRecordSeverities.TryParse(severity, out var named))
            {
                filter = named;
            }
            else
            {
                errors.Add(Error(ErrorCodes.Enum, nameof(QueryAtrReportRecords.Severity),
                    $"severity is one of {AtrRecordSeverities.TokenList}."));
            }
        }

        if (snapshot is not null && !SnapshotIds.IsValid(snapshot))
        {
            errors.Add(Error(ErrorCodes.RegularExpression, nameof(QueryAtrReportRecords.Snapshot),
                "snapshot is a snapshotId this service returned."));
        }

        RecordCursor? position = null;
        if (cursor is not null)
        {
            if (!cursors.TryDecode(cursor, out position) || position.Report != report
                || (severity is not null && filter is not null && position.Severity != filter)
                || (snapshot is not null && position.SnapshotId != snapshot))
            {
                errors.Add(Error(ErrorCodes.InvalidCursor, nameof(QueryAtrReportRecords.Cursor),
                    "cursor is not a nextCursor this service issued for this report, filter and snapshot; start from the first page."));
                position = null;
            }
            else
            {
                filter = position.Severity;
            }
        }

        return errors.Count > 0
            ? (null, errors)
            : (new RecordQuery(pageSize, filter, position?.SnapshotId ?? snapshot, position?.Position ?? 0), errors);
    }

    private static ResponseError Error(string errorCode, string fieldName, string message) =>
        new() { ErrorCode = errorCode, FieldName = fieldName, Message = message };
}
