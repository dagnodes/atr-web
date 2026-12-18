using Microsoft.AspNetCore.Http;

namespace ATR.Web.Platform.Endpoints;

/// <summary>A 200 whose JSON body was serialized before the result runs, so running it sends bytes and does not
/// call a getter or a converter (<see cref="EndpointConventions.ProducesEnvelope{TEnvelope}"/>).</summary>
internal sealed class WholeEnvelopeResult(byte[] body) : IResult
{
    public async Task ExecuteAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        var response = httpContext.Response;
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = "application/json; charset=utf-8";
        response.ContentLength = body.Length;
        await response.Body.WriteAsync(body, httpContext.RequestAborted).ConfigureAwait(false);
    }
}
