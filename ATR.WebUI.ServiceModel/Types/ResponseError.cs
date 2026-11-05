namespace ATR.WebUI.ServiceModel.Types;

/// <summary>One rejected request field.</summary>
public sealed class ResponseError
{
    public required string ErrorCode { get; set; }

    /// <summary>The field's camelCase name as the request spells it (<c>take</c>).</summary>
    public required string FieldName { get; set; }

    public required string Message { get; set; }

    public Dictionary<string, string>? Meta { get; set; }
}
