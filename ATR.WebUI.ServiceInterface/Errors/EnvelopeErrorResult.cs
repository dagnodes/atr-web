using ATR.WebUI.ServiceModel.Types;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;

namespace ATR.WebUI.ServiceInterface.Errors;

/// <summary>
/// The typed result of an expected failure: a rejected query parameter or an unknown report. It is written by
/// <see cref="EnvelopeErrorWriter"/>, so the body is the endpoint's envelope, exactly as for an exception.
/// </summary>
public sealed class EnvelopeErrorResult : IResult, IStatusCodeHttpResult
{
    private readonly ResponseStatus _status;

    private EnvelopeErrorResult(int statusCode, ResponseStatus status)
    {
        StatusCode = statusCode;
        _status = status;
    }

    public int StatusCode { get; }

    int? IStatusCodeHttpResult.StatusCode => StatusCode;

    /// <summary>400 <c>ValidationException</c>, one <see cref="ResponseError"/> per rejected parameter.</summary>
    public static EnvelopeErrorResult Validation(List<ResponseError> errors) => new(StatusCodes.Status400BadRequest,
        new ResponseStatus
        {
            ErrorCode = "ValidationException",
            Message = "One or more request parameters are invalid.",
            Errors = errors,
        });

    /// <summary>404 <c>NotFound</c>.</summary>
    public static EnvelopeErrorResult NotFound(string message) => new(StatusCodes.Status404NotFound,
        new ResponseStatus { ErrorCode = "NotFound", Message = message });

    public Task ExecuteAsync(HttpContext httpContext) =>
        EnvelopeErrorWriter.WriteAsync(httpContext, StatusCode, _status, null);
}
