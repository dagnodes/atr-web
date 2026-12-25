namespace ATR.Web.Platform.Errors;

/// <summary>The keys this project sets in the <c>Meta</c> of an error. The serializer writes a dictionary's key
/// unchanged, so each is spelled as a client reads it: in camelCase, as the properties around it.</summary>
internal static class ErrorMetaKeys
{
    /// <summary>On every error: the id that finds its log line.</summary>
    public const string TraceId = "traceId";

    /// <summary>With <see cref="ErrorCodes.WrongSessionHost"/>: the host name to sign in under.</summary>
    public const string SessionHost = "sessionHost";
}
