using ATR.Web.Platform.Errors;

namespace ATR.Web.ServiceInterface.Records;

/// <summary>
/// A report's capture could not be read after the reader resolved its <c>current</c> a second time, the snapshot root
/// is missing, or an entry of the tree is not in the form the collector writes. The message is written to the client;
/// the inner exception, which names a path, goes to the log alone.
/// </summary>
public sealed class SnapshotUnavailableException : Exception, IHasStatusCode, IHasErrorCode
{
    public SnapshotUnavailableException()
        : this(null)
    {
    }

    public SnapshotUnavailableException(Exception? innerException)
        : base("The report snapshot could not be read.", innerException)
    {
    }

    public SnapshotUnavailableException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    public int StatusCode => 503;

    public string ErrorCode => ReportErrorCodes.SnapshotUnavailable;
}
