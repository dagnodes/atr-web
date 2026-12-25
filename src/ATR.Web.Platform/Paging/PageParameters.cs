using System.Globalization;
using System.Text.Json.Nodes;
using ATR.Web.Platform.Errors;
using ATR.Web.PlatformModel.Types;
using Microsoft.OpenApi;

namespace ATR.Web.Platform.Paging;

/// <summary>
/// The request half of the paging contract, the same for every paged list: <c>limit</c>, a whole number from 1 to
/// <see cref="MaxLimit"/>, and an opaque <c>cursor</c> (<see cref="CursorCodec"/>). Both bind as strings, so a value
/// that is not a number reaches the check and is reported against its field, as every other rejection is; nothing
/// is clamped. A parameter given twice binds as the values joined by a comma and is rejected as not an integer.
/// The response half is the envelope's own properties: <c>Items</c>, <c>Limit</c>, <c>HasMore</c> and
/// <c>NextCursor</c>.
/// </summary>
public static class PageParameters
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 100;

    // The field's name in an error. The platform does not reference the request classes, so it has no nameof.
    private const string LimitField = "Limit";

    /// <summary>Returns the page size <paramref name="limit"/> asks for, <see cref="DefaultLimit"/> without one.
    /// A value outside the form adds its error to <paramref name="errors"/>, and the caller answers a 400.</summary>
    public static int ReadLimit(string? limit, List<ResponseError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (limit is null)
        {
            return DefaultLimit;
        }

        if (limit.Length is 0 or > 9 || !limit.All(char.IsAsciiDigit))
        {
            errors.Add(Error(ErrorCodes.NotAnInteger));
            return DefaultLimit;
        }

        var pageSize = int.Parse(limit, CultureInfo.InvariantCulture);
        if (pageSize is < 1 or > MaxLimit)
        {
            errors.Add(Error(ErrorCodes.InclusiveBetween));
        }

        return pageSize;
    }

    /// <summary>The type the check of <c>limit</c> accepts, for an operation's document: the parameter binds as
    /// a string, and the generated client sends a number.</summary>
    public static OpenApiSchema LimitSchema() => new()
    {
        Type = JsonSchemaType.Integer,
        Format = "int32",
        Minimum = "1",
        Maximum = MaxLimit.ToString(CultureInfo.InvariantCulture),
        Default = JsonValue.Create(DefaultLimit),
    };

    /// <summary>The form of <c>cursor</c>, for an operation's document.</summary>
    public static OpenApiSchema CursorSchema() => new() { Type = JsonSchemaType.String, MaxLength = CursorCodec.MaxLength };

    private static ResponseError Error(string errorCode) =>
        new() { ErrorCode = errorCode, FieldName = LimitField, Message = "limit is a whole number from 1 to 100." };
}
