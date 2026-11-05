using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;

namespace ATR.WebUI.ServiceInterface.Errors;

/// <summary>Writes every exception that reaches <c>UseExceptionHandler</c> as the endpoint's envelope.</summary>
public sealed class EnvelopeExceptionHandler(IHostEnvironment environment) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception,
        CancellationToken cancellationToken)
    {
        var (statusCode, status) = ExceptionMapper.Map(exception, environment.IsDevelopment());
        await EnvelopeErrorWriter.WriteAsync(httpContext, statusCode, status, exception).ConfigureAwait(false);
        return true;
    }
}
