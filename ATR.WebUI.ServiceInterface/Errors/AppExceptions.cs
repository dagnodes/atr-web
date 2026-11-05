namespace ATR.WebUI.ServiceInterface.Errors;

/// <summary>
/// The snapshot directory could not be read after the reader resolved <c>current</c> a second time, or <c>current</c>
/// is not a link to a run. The message is written to the client; the inner exception, which names a path, goes to the
/// log alone.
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

    public string ErrorCode => "SnapshotUnavailable";
}

/// <summary>
/// A cursor or a <c>snapshot</c> parameter names a run the collector has pruned, so the walk cannot continue on the
/// run it started on. The client starts again from the first page.
/// </summary>
public sealed class CursorExpiredException : Exception, IHasStatusCode, IHasErrorCode
{
    public CursorExpiredException()
        : this(null)
    {
    }

    public CursorExpiredException(Exception? innerException)
        : base("The snapshot this request reads is no longer kept; start again from the first page.", innerException)
    {
    }

    public CursorExpiredException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    public int StatusCode => 410;

    public string ErrorCode => "CursorExpired";
}
