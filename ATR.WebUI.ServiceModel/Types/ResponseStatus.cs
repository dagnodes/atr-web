namespace ATR.WebUI.ServiceModel.Types;

/// <summary>The error half of every envelope; omitted on success.</summary>
public sealed class ResponseStatus
{
    /// <summary>Stable machine code: <c>ValidationException</c>, <c>NotFound</c>, <c>SnapshotUnavailable</c>, ….</summary>
    public required string ErrorCode { get; set; }

    public string? Message { get; set; }

    /// <summary>Set only in the Development environment.</summary>
    public string? StackTrace { get; set; }

    /// <summary>One entry per rejected request field.</summary>
    public List<ResponseError>? Errors { get; set; }

    /// <summary>Holds <c>traceId</c> on every error.</summary>
    public Dictionary<string, string>? Meta { get; set; }
}
