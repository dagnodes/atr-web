namespace ATR.WebUI.ServiceModel.Types;

/// <summary>A field that holds bytes, such as a path, which may not be valid UTF-8.</summary>
public sealed class AtrRawText
{
    /// <summary>The bytes decoded as UTF-8, each invalid sequence replaced by U+FFFD.</summary>
    public required string Text { get; set; }

    /// <summary>The exact bytes, present only when they are not valid UTF-8.</summary>
    public string? RawBase64 { get; set; }
}
