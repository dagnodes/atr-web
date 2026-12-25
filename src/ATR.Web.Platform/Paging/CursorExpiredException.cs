using ATR.Web.Platform.Errors;

namespace ATR.Web.Platform.Paging;

/// <summary>
/// A cursor names a list that is no longer kept, so the walk cannot continue on what it started on: a 410. The
/// client starts again from the first page. The message is written to the client; the inner exception goes to the
/// log alone.
/// </summary>
public sealed class CursorExpiredException : Exception, IHasStatusCode, IHasErrorCode
{
    public CursorExpiredException()
        : this(null)
    {
    }

    public CursorExpiredException(Exception? innerException)
        : base("What this cursor reads is no longer kept; start again from the first page.", innerException)
    {
    }

    public CursorExpiredException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    public int StatusCode => 410;

    public string ErrorCode => ErrorCodes.CursorExpired;
}
