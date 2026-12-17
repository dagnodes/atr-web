using ATR.Web.Platform.Endpoints;
using ATR.Web.Platform.Errors;
using ATR.Web.PlatformModel.Types;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace ATR.Web.Platform.Configure;

public static class Errors
{
    /// <summary>Every error leaves through <see cref="EnvelopeErrorWriter"/>: thrown exceptions through
    /// <see cref="EnvelopeExceptionHandler"/>, empty framework responses through
    /// <see cref="EnvelopeProblemDetailsWriter"/>, which is registered first so it is asked first.</summary>
    public static WebApplicationBuilder AddErrors(this WebApplicationBuilder builder)
    {
        builder.Services.AddSingleton<IProblemDetailsWriter, EnvelopeProblemDetailsWriter>();
        builder.Services.AddProblemDetails();
        builder.Services.AddExceptionHandler<EnvelopeExceptionHandler>();
        return builder;
    }

    public static WebApplication UseErrors(this WebApplication app)
    {
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        return app;
    }

    /// <summary>An <c>/api</c> path that no endpoint matches is a 404 <see cref="ErrorResponse"/>, whatever the method,
    /// and is never handed to the SPA fallback.</summary>
    public static WebApplication MapApiFallback(this WebApplication app)
    {
        app.MapFallback("/api/{**path}", () => EnvelopeErrorResult.NotFound("No API endpoint matches the request."))
            .ProducesEnvelope<ErrorResponse>()
            .WithName("ApiNotFound")
            .ExcludeFromDescription();
        return app;
    }
}
