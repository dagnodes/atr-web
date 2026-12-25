using ATR.Web.Platform.Errors;

namespace ATR.Web.ServiceInterface.Records;

/// <summary>The error codes of the reports feature, beside the platform's <see cref="ErrorCodes"/>, which names no
/// snapshot.</summary>
internal static class ReportErrorCodes
{
    /// <summary>A report's capture could not be read.</summary>
    public const string SnapshotUnavailable = "SnapshotUnavailable";

    /// <summary>A field is not a snapshot id this service returned.</summary>
    public const string InvalidSnapshot = "InvalidSnapshot";
}
