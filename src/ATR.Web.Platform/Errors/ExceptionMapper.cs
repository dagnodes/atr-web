using ATR.Web.Platform.Configure;
using ATR.Web.PlatformModel.Types;
using Microsoft.AspNetCore.Http;

namespace ATR.Web.Platform.Errors;

/// <summary>
/// Maps an exception that reached the pipeline to a status and a <see cref="ResponseStatus"/>. An exception that
/// declares <see cref="IHasStatusCode"/> keeps its own message, which is written for the client; a framework
/// <see cref="BadHttpRequestException"/> keeps its status; every other exception is a bug and maps to 500, whose
/// message outside Development is generic, since it may hold a path or a value. The log has the exception's type
/// and stack trace, and the message of a file's error alone (<see cref="ExceptionSummary"/>).
/// </summary>
public static class ExceptionMapper
{
    public const string GenericMessage = "An unexpected error occurred.";

    public static (int StatusCode, ResponseStatus Status) Map(Exception exception, bool development)
    {
        ArgumentNullException.ThrowIfNull(exception);
        switch (exception)
        {
            case IHasStatusCode declared:
                return (declared.StatusCode, new ResponseStatus
                {
                    ErrorCode = (exception as IHasErrorCode)?.ErrorCode ?? EnvelopeErrorWriter.ErrorCodeFor(declared.StatusCode),
                    Message = exception.Message,
                });
            case BadHttpRequestException badRequest:
                // The message quotes the request's own value, so it is shown in Development alone.
                return (badRequest.StatusCode, new ResponseStatus
                {
                    ErrorCode = EnvelopeErrorWriter.ErrorCodeFor(badRequest.StatusCode),
                    Message = development ? badRequest.Message : ReasonFor(badRequest.StatusCode),
                });
            default:
                return (StatusCodes.Status500InternalServerError, new ResponseStatus
                {
                    ErrorCode = EnvelopeErrorWriter.ErrorCodeFor(StatusCodes.Status500InternalServerError),
                    Message = development ? exception.Message : GenericMessage,
                });
        }
    }

    internal static string ReasonFor(int statusCode) => Microsoft.AspNetCore.WebUtilities.ReasonPhrases.GetReasonPhrase(statusCode);
}
