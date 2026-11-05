using ATR.WebUI.ServiceModel.Types;
using Microsoft.AspNetCore.Http;

namespace ATR.WebUI.ServiceInterface.Errors;

/// <summary>
/// Writes the empty-body responses the framework produces under <c>/api</c> (a 400 from parameter binding, a 404,
/// a 405, a 415) as the endpoint's envelope. <c>UseStatusCodePages</c> reaches it through <c>IProblemDetailsService</c>,
/// which asks each writer in registration order, so it is registered ahead of <c>AddProblemDetails</c>.
/// </summary>
public sealed class EnvelopeProblemDetailsWriter : IProblemDetailsWriter
{
    public bool CanWrite(ProblemDetailsContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.HttpContext.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase);
    }

    public ValueTask WriteAsync(ProblemDetailsContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var statusCode = context.HttpContext.Response.StatusCode;
        var status = new ResponseStatus
        {
            ErrorCode = EnvelopeErrorWriter.ErrorCodeFor(statusCode),
            Message = ExceptionMapper.ReasonFor(statusCode),
        };
        return new ValueTask(EnvelopeErrorWriter.WriteAsync(context.HttpContext, statusCode, status, context.Exception));
    }
}
