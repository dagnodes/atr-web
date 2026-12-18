using System.Text.RegularExpressions;

namespace ATR.Web.ServiceInterface.Records;

/// <summary>
/// The id of a capture: when its command started, in UTC, as <c>yyyyMMddTHHmmssZ</c>. It names the capture's directory
/// and is the whole text of the <c>current</c> link that publishes it, the <c>snapshotId</c> of the API and of a cursor,
/// and the <c>snapshot</c> parameter. One check serves each: the reader does not join a name to a path before it.
/// An id is unique within its report alone; a capture is named by the pair of report and id.
/// </summary>
public static partial class SnapshotIds
{
    /// <summary>The form of an id, as the OpenAPI document states it for <c>snapshot</c>.</summary>
    public const string Pattern = "^[0-9]{8}T[0-9]{6}Z$";

    /// <summary>True for a value of the id's form, ASCII digits alone and nothing after the <c>Z</c>.</summary>
    public static bool IsValid(string? value) => value is not null && IdPattern().IsMatch(value);

    [GeneratedRegex(@"^[0-9]{8}T[0-9]{6}Z\z", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();
}
