using System.Globalization;
using System.Text;

namespace ATR.Web.Platform.Configure;

/// <summary>
/// Stands in for an exception in the log, with a text of its own: the type and the <see cref="Exception.HResult"/> of
/// the exception and of each one inside it, and the methods each passed through. The text has at most
/// <see cref="MaxLength"/> characters.
/// <para>A message is written for an error of a file alone (<see cref="IsFileError"/>), where the path tells one fault
/// of the host from another, and the service builds that path from its own settings and names. Another message is left
/// out: .NET quotes the value it could not parse or find, which may be a request's or a report's, and the log holds
/// neither.</para>
/// </summary>
internal sealed class ExceptionSummary : Exception
{
    public const int MaxLength = 12 * 1024;
    private const int MaxExceptions = 8;
    private const int MaxStackTraceLength = 4 * 1024;
    private const int MaxMessageLength = 2 * 1024;
    private const string Cut = " (cut)";

    private readonly string _text;

    private ExceptionSummary(string text) => _text = text;

    /// <summary>Summarizes <paramref name="exception"/>. <paramref name="withMessages"/> keeps every message, for
    /// a start that failed: they tell the operator which setting or file stopped it, and a start does not deal with
    /// a request.</summary>
    public static ExceptionSummary Of(Exception exception, bool withMessages)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var text = new StringBuilder();
        var current = exception;
        for (var depth = 0; current is not null && depth < MaxExceptions; depth++, current = current.InnerException)
        {
            text.Append(depth == 0 ? "" : "\n ---> ");
            text.Append(CultureInfo.InvariantCulture, $"{current.GetType()} (0x{current.HResult:X8})");
            if (withMessages || IsFileError(current))
            {
                text.Append(": ").Append(Shorten(current.Message, MaxMessageLength));
            }

            if (current.StackTrace is { } stackTrace)
            {
                text.Append('\n').Append(Shorten(stackTrace, MaxStackTraceLength));
            }
        }

        if (current is not null)
        {
            text.Append("\n ---> ...").Append(Cut);
        }

        return new ExceptionSummary(Shorten(text.ToString(), MaxLength));
    }

    /// <summary>True for the exceptions the file system's calls throw, by their exact types: other exceptions derive
    /// from <see cref="IOException"/>, among them the one of a request that could not be read.</summary>
    private static bool IsFileError(Exception exception) =>
        exception.GetType() == typeof(IOException)
        || exception.GetType() == typeof(FileNotFoundException)
        || exception.GetType() == typeof(DirectoryNotFoundException)
        || exception.GetType() == typeof(UnauthorizedAccessException);

    /// <summary>What a formatter writes for the exception.</summary>
    public override string ToString() => _text;

    private static string Shorten(string value, int maxLength) =>
        value.Length <= maxLength ? value : string.Concat(value.AsSpan(0, maxLength - Cut.Length), Cut);
}
