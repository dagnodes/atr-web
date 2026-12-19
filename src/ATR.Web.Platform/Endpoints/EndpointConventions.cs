using System.Text.Json;
using ATR.Web.Platform.Errors;
using ATR.Web.PlatformModel.Types;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ATR.Web.Platform.Endpoints;

/// <summary>The envelope type an endpoint writes for success and for every error.</summary>
public sealed record EnvelopeMetadata(Type EnvelopeType);

/// <summary>Marks an <c>/api</c> endpoint that answers without a credential. The access gate requires one of every
/// endpoint that lacks the mark, so an endpoint added without a thought for access is a closed one.</summary>
public sealed record AnonymousAccessMetadata;

public static class EndpointConventions
{
    private static readonly int[] ResponseStatusCodes =
    [
        StatusCodes.Status200OK,
        StatusCodes.Status400BadRequest,
        StatusCodes.Status401Unauthorized,
        StatusCodes.Status403Forbidden,
        StatusCodes.Status404NotFound,
        StatusCodes.Status410Gone,
        StatusCodes.Status429TooManyRequests,
        StatusCodes.Status500InternalServerError,
        StatusCodes.Status503ServiceUnavailable,
    ];

    /// <summary>
    /// Declares <typeparamref name="TEnvelope"/> as the body of every status the endpoint returns, in OpenAPI
    /// and to <c>EnvelopeErrorWriter</c>, and writes the endpoint's success whole or not at all
    /// (<see cref="WriteWholeAsync{TEnvelope}"/>).
    /// </summary>
    public static RouteHandlerBuilder ProducesEnvelope<TEnvelope>(this RouteHandlerBuilder builder)
        where TEnvelope : class, IHasResponseStatus, new()
    {
        builder.WithMetadata(new EnvelopeMetadata(typeof(TEnvelope)), new ConventionMark(typeof(TEnvelope)));
        // Placed first, not added: the filters of the endpoint's groups and those the endpoint took before this
        // call are in the list already, and one added later is appended. So this filter is outside every other,
        // and a filter that answers in the handler's place, or replaces its result, returns to this one and not
        // to the response.
        Func<EndpointFilterFactoryContext, EndpointFilterDelegate, EndpointFilterDelegate> whole =
            (_, next) => context => WriteWholeAsync<TEnvelope>(context, next);
        builder.Add(endpoint => endpoint.FilterFactories.Insert(0, whole));
        // A later convention can still put a filter at the head of the list, as a second ProducesEnvelope does;
        // AddEndpointFilter appends. The request delegate is built from the list before the finally conventions
        // run, so the order this finally convention reads is the order that answers. It requires this filter
        // first and once, and otherwise stops the build of the endpoint, which the start runs. The lambda does
        // not capture a variable, so a second call for the same envelope inserts this same delegate, and the count
        // finds it twice.
        // Not caught: a convention that puts a filter ahead of this one together with a finally convention,
        // registered before this call, that takes that filter out of the list again. The delegate was built
        // with it and this check reads a list without it. That takes two conventions written for the purpose.
        builder.Finally(endpoint =>
        {
            if (endpoint.FilterFactories.Count(factory => ReferenceEquals(factory, whole)) != 1
                || !ReferenceEquals(endpoint.FilterFactories[0], whole))
            {
                throw new InvalidOperationException(
                    $"{(endpoint as RouteEndpointBuilder)?.RoutePattern.RawText ?? endpoint.DisplayName}: an endpoint "
                    + "filter stands outside the one ProducesEnvelope<T>() installs; call ProducesEnvelope<T>() once "
                    + "and add filters with AddEndpointFilter.");
            }
        });
        foreach (var statusCode in ResponseStatusCodes)
        {
            builder.Produces<TEnvelope>(statusCode, "application/json");
        }

        return builder;
    }

    /// <summary>
    /// Serializes a success completely, once, with the HTTP JSON options, before any byte of it is sent. A result
    /// that writes its value to the response as it serializes it cannot take back what it wrote: an exception from
    /// a getter or a converter part-way reaches a client as a 500 whose body begins with the success, or as a 200
    /// that ends mid-body. Here such an exception is thrown before the first byte, so the error pipeline answers
    /// with its ordinary 500 envelope.
    /// </summary>
    /// <remarks>
    /// <para>A handler, or a filter in its place, returns <c>Ok&lt;TEnvelope&gt;</c>, a <c>Results&lt;…&gt;</c> union
    /// that holds one, or an <see cref="EnvelopeErrorResult"/>, which stays on its own writer. Any other result is
    /// refused with an exception before it runs, since it would write to the response by itself.</para>
    /// <para>A parameter that did not bind is answered here, before any other filter and without the handler:
    /// the framework has set its 400, and the status pages write the envelope.</para>
    /// <para>An exception of the handler keeps what it declares (<see cref="IHasStatusCode"/>): a 410, a 503. One
    /// thrown while the envelope is serialized does not: it is wrapped, so a getter that throws such an exception
    /// is a 500 and its message stays in the log.</para>
    /// <para>Not covered: a connection that ends while the bytes are sent, the error writer, which serializes the
    /// declared envelope itself, a handler that writes to the response before it returns, and a filter that
    /// a pair of conventions places outside this one and hides from the check of
    /// <see cref="ProducesEnvelope{TEnvelope}"/>.</para>
    /// </remarks>
    private static async ValueTask<object?> WriteWholeAsync<TEnvelope>(EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
        where TEnvelope : class, IHasResponseStatus, new()
    {
        // The framework sets the status of a parameter that did not bind before the first filter runs, and calls
        // the handler only if the status is below 400 when the last filter has run. So the answer is given here:
        // a filter further in that set the status back would have the handler run without its parameter, or
        // leave a 200 with no body.
        if (context.HttpContext.Response.StatusCode >= StatusCodes.Status400BadRequest)
        {
            return TypedResults.Empty;
        }

        var result = await next(context).ConfigureAwait(false);
        if (result is INestedHttpResult union)
        {
            result = union.Result;
        }

        switch (result)
        {
            case Ok<TEnvelope> { Value: { } envelope }:
                return new WholeEnvelopeResult(Serialize(envelope, context.HttpContext));
            case EnvelopeErrorResult:
                return result;
            default:
                throw new InvalidOperationException(
                    $"An endpoint that declares {typeof(TEnvelope).Name} returned {result?.GetType().Name ?? "null"}; "
                    + $"it returns Ok<{typeof(TEnvelope).Name}> or an EnvelopeErrorResult.");
        }
    }

    private static WholeEnvelopeBody Serialize<TEnvelope>(TEnvelope envelope, HttpContext context)
    {
        var options = context.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value;
        try
        {
            return WholeEnvelopeBody.Serialize(envelope, options.SerializerOptions);
        }
        catch (Exception exception)
        {
            // Whatever the exception is where a handler throws it, here a getter or a converter threw it: the
            // wrapper does not implement IHasStatusCode, so the answer is the generic 500.
            throw new InvalidOperationException($"The {typeof(TEnvelope).Name} of a success could not be serialized.",
                exception);
        }
    }

    /// <summary>Lets the endpoint answer a request that carries no API key and no session: the sign-in, which
    /// is where a credential is presented, and the sign-out, which only expires a cookie.</summary>
    public static RouteHandlerBuilder AllowWithoutCredential(this RouteHandlerBuilder builder) =>
        builder.WithMetadata(new AnonymousAccessMetadata());

    /// <summary>
    /// Throws <see cref="InvalidOperationException"/> naming every endpoint under <c>/api</c> that lacks
    /// <see cref="ProducesEnvelope{TEnvelope}"/> or <c>WithName</c>. <c>Program</c> calls it after the last endpoint is
    /// mapped, so the host does not start with an endpoint whose errors would fall back to a framework body or
    /// whose success is written as it is serialized. The call is known by <see cref="ConventionMark"/>, which no
    /// other code can build: an <see cref="EnvelopeMetadata"/> a caller adds by itself declares a body and does not
    /// install the filter. The mark shows that the convention ran, not what the handler does with the response.
    /// </summary>
    public static void VerifyApiEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var offenders = endpoints.DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(endpoint => IsApiRoute(endpoint.RoutePattern.RawText))
            .Where(endpoint => endpoint.Metadata.GetMetadata<ConventionMark>() is not { } mark
                               || endpoint.Metadata.GetMetadata<EnvelopeMetadata>()?.EnvelopeType != mark.EnvelopeType
                               || endpoint.Metadata.GetMetadata<IEndpointNameMetadata>() is null)
            .Select(endpoint => endpoint.DisplayName ?? endpoint.RoutePattern.RawText)
            .ToList();
        if (offenders.Count > 0)
        {
            throw new InvalidOperationException(
                "These /api endpoints lack ProducesEnvelope<T>() or WithName(): " + string.Join(", ", offenders));
        }
    }

    /// <summary>What <see cref="ProducesEnvelope{TEnvelope}"/> alone leaves on an endpoint, beside the filter it
    /// installs, which an endpoint does not show.</summary>
    private sealed record ConventionMark(Type EnvelopeType);

    private static bool IsApiRoute(string? pattern)
    {
        var path = (pattern ?? "").TrimStart('/');
        // Route matching ignores case, so a pattern mapped as /API is an /api endpoint too.
        return path.Equals("api", StringComparison.OrdinalIgnoreCase)
               || path.StartsWith("api/", StringComparison.OrdinalIgnoreCase);
    }
}
