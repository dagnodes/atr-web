namespace ATR.Web.Platform.Errors;

/// <summary>The error codes that are not the name of a status. A client branches on them, so a published value is not
/// renamed. A failure without a code here has the name of its status
/// (<see cref="EnvelopeErrorWriter.ErrorCodeFor"/>).</summary>
public static class ErrorCodes
{
    /// <summary>The <c>Host</c> is not a name the service answers under.</summary>
    public const string InvalidHost = "InvalidHost";

    /// <summary>A sign-in under a host name other than the one sessions live under.</summary>
    public const string WrongSessionHost = "WrongSessionHost";

    /// <summary>The API key is accepted, and its budget of requests is used up.</summary>
    public const string QuotaExceeded = "QuotaExceeded";

    /// <summary>The request waited for a place among the requests answered at one time, and none came back.</summary>
    public const string ServiceBusy = "ServiceBusy";

    /// <summary>The list a cursor walks is no longer kept.</summary>
    public const string CursorExpired = "CursorExpired";

    /// <summary>One or more fields of the request are rejected.</summary>
    public const string ValidationException = "ValidationException";

    /// <summary>A field is not a whole number.</summary>
    public const string NotAnInteger = "NotAnInteger";

    /// <summary>A field is outside its two limits.</summary>
    public const string OutOfRange = "OutOfRange";

    /// <summary>A field is not one of its allowed values.</summary>
    public const string UnknownValue = "UnknownValue";

    /// <summary>A cursor was not issued for this request.</summary>
    public const string InvalidCursor = "InvalidCursor";

    /// <summary>The failure's status has no name.</summary>
    public const string Unnamed = "Error";
}
