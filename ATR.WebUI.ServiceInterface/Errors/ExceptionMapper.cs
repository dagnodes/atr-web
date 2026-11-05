using ATR.WebUI.ServiceModel.Types;
using Microsoft.AspNetCore.Http;

namespace ATR.WebUI.ServiceInterface.Errors;

/// <summary>
/// Maps an exception that reached the pipeline to a status and a <see cref="ResponseStatus"/>. An exception that
/// declares <see cref="IHasStatusCode"/> keeps its own message, which is written for the client; a framework
/// <see cref="BadHttpRequestException"/> keeps its status; every other exception is a bug and maps to 500, whose
/// message outside Development is generic so that a path or a value in it stays in the log.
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
