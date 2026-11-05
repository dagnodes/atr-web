using ATR.WebUI.ServiceInterface.Records;
using ATR.WebUI.ServiceModel.Types;

namespace ATR.WebUI.ServiceInterface.Endpoints;

/// <summary>A validated <c>/records</c> query: the page size, the severity filter and where the page starts.</summary>
internal sealed record RecordQuery(int Limit, AtrSeverity? Severity, RecordCursor? Cursor);

/// <summary>
/// Validates the query parameters of <c>/api/reports/{report}/records</c>. They bind as strings, so a value that is
/// not a number reaches this check and is reported against its field, as every other rejection is; nothing is
/// clamped. A parameter given twice binds as the values joined by a comma and is rejected as not an integer, not a
/// severity, or not a cursor.
/// </summary>
internal static class QueryValidation
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 100;

    public static (RecordQuery? Query, List<ResponseError> Errors) Validate(string report, string? limit,
        string? severity, string? cursor, CursorSigner signer)
    {
        var errors = new List<ResponseError>();

        var pageSize = DefaultLimit;
        if (limit is not null)
        {
            if (limit.Length is 0 or > 9 || !limit.All(char.IsAsciiDigit))
            {
                errors.Add(Error("NotAnInteger", "limit", "limit is a whole number from 1 to 100."));
            }
            else
            {
                pageSize = int.Parse(limit, System.Globalization.CultureInfo.InvariantCulture);
                if (pageSize is < 1 or > MaxLimit)
                {
                    errors.Add(Error("OutOfRange", "limit", "limit is a whole number from 1 to 100."));
                }
            }
        }

        AtrSeverity? filter = null;
        if (severity is not null)
        {
            filter = CursorSigner.TryParseSeverity(severity);
            if (filter is null)
            {
                errors.Add(Error("UnknownValue", "severity", "severity is one of ok, info, attention, unreadable."));
            }
        }

        RecordCursor? position = null;
        if (cursor is not null)
        {
            position = signer.TryDecode(cursor);
            if (position is null || position.Report != report
                || (severity is not null && filter is not null && position.Severity != filter))
            {
                errors.Add(Error("InvalidCursor", "cursor",
                    "cursor is not a nextCursor this service issued for this report and filter; start from the first page."));
                position = null;
            }
            else
            {
                filter = position.Severity;
            }
        }

        return errors.Count > 0 ? (null, errors) : (new RecordQuery(pageSize, filter, position), errors);
    }

    private static ResponseError Error(string errorCode, string fieldName, string message) =>
        new() { ErrorCode = errorCode, FieldName = fieldName, Message = message };
}
