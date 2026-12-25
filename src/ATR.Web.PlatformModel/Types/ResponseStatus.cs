namespace ATR.Web.PlatformModel.Types;

/// <summary>The error half of every envelope; omitted on success.</summary>
public sealed class ResponseStatus
{
    /// <summary>The identifier a client branches on, such as <c>NotFound</c> or <c>SnapshotUnavailable</c>; for
    /// a rejected request the code of the first of <see cref="Errors"/>. A published code is not renamed.</summary>
    public required string ErrorCode { get; set; }

    /// <summary>The reason, for a person. Outside the Development environment the message of an unexpected failure
    /// is generic, and <c>traceId</c> in <see cref="Meta"/> finds its log line.</summary>
    public string? Message { get; set; }

    /// <summary>Set only in the Development environment.</summary>
    public string? StackTrace { get; set; }

    /// <summary>One entry per rejected request field.</summary>
    public List<ResponseError>? Errors { get; set; }

    /// <summary>Holds <c>traceId</c> on every error.</summary>
    public Dictionary<string, string>? Meta { get; set; }
}
