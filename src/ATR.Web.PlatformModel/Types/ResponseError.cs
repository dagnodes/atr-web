namespace ATR.Web.PlatformModel.Types;

/// <summary>One rejected request field.</summary>
public sealed class ResponseError
{
    /// <summary>The rule the field broke, such as <c>InclusiveBetween</c> or <c>Enum</c>.</summary>
    public required string ErrorCode { get; set; }

    /// <summary>The property of the request as its class declares it, such as <c>Limit</c>.</summary>
    public required string FieldName { get; set; }

    public required string Message { get; set; }

    public Dictionary<string, string>? Meta { get; set; }
}
