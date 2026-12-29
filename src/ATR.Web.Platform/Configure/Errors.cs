using ATR.Web.Platform.Access;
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
    /// <see cref="EnvelopeProblemDetailsWriter"/>, which is registered first so it is asked first. The log's event for a
    /// request (<see cref="RequestLog"/>) is registered here because it is what reports an error.</summary>
    public static WebApplicationBuilder AddErrors(this WebApplicationBuilder builder)
    {
        builder.Services.AddSingleton<IProblemDetailsWriter, EnvelopeProblemDetailsWriter>();
        builder.Services.AddProblemDetails();
        builder.Services.AddExceptionHandler<EnvelopeExceptionHandler>();
        builder.Services.AddSingleton<UnauthenticatedRequestLogLimiter>();
        builder.Services.AddSingleton<RequestLog>();
        return builder;
    }

    /// <summary>Puts the error handling into the pipeline, and around it the request's event in the log, so an
    /// application that handles errors reports them.</summary>
    public static WebApplication UseErrors(this WebApplication app)
    {
        app.Use((context, next) =>
            context.RequestServices.GetRequiredService<RequestLog>().RunAsync(context, next));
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
