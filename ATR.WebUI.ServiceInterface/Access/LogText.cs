namespace ATR.WebUI.ServiceInterface.Access;

internal static class LogText
{
    /// <summary>A request header as a log line may hold it: bounded, and without control characters.</summary>
    public static string Printable(string value)
    {
        var text = value.Length > 128 ? value[..128] : value;
        return string.Create(text.Length, text, static (span, source) =>
        {
            for (var index = 0; index < span.Length; index++)
            {
                span[index] = char.IsControl(source[index]) ? '?' : source[index];
            }
        });
    }
}
