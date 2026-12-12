using ATR.WebUI.ServiceModel.Types;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ATR.WebUI.ServiceInterface.Endpoints;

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

    /// <summary>Declares <typeparamref name="TEnvelope"/> as the body of every status the endpoint returns, in OpenAPI
    /// and to <c>EnvelopeErrorWriter</c>.</summary>
    public static RouteHandlerBuilder ProducesEnvelope<TEnvelope>(this RouteHandlerBuilder builder)
        where TEnvelope : class, IHasResponseStatus, new()
    {
        builder.WithMetadata(new EnvelopeMetadata(typeof(TEnvelope)));
        foreach (var statusCode in ResponseStatusCodes)
        {
            builder.Produces<TEnvelope>(statusCode, "application/json");
        }

        return builder;
    }

    /// <summary>Lets the endpoint answer a request that carries no API key and no session: the sign-in, which
    /// is where a credential is presented, and the sign-out, which only expires a cookie.</summary>
    public static RouteHandlerBuilder AllowWithoutCredential(this RouteHandlerBuilder builder) =>
        builder.WithMetadata(new AnonymousAccessMetadata());

    /// <summary>
    /// Throws <see cref="InvalidOperationException"/> naming every endpoint under <c>/api</c> that lacks
    /// <see cref="ProducesEnvelope{TEnvelope}"/> or <c>WithName</c>. <c>Program</c> calls it after the last endpoint is
    /// mapped, so the host does not start with an endpoint whose errors would fall back to a framework body.
    /// </summary>
    public static void VerifyApiEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var offenders = endpoints.DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(endpoint => IsApiRoute(endpoint.RoutePattern.RawText))
            .Where(endpoint => endpoint.Metadata.GetMetadata<EnvelopeMetadata>() is null
                               || endpoint.Metadata.GetMetadata<IEndpointNameMetadata>() is null)
            .Select(endpoint => endpoint.DisplayName ?? endpoint.RoutePattern.RawText)
            .ToList();
        if (offenders.Count > 0)
        {
            throw new InvalidOperationException(
                "These /api endpoints lack ProducesEnvelope<T>() or WithName(): " + string.Join(", ", offenders));
        }
    }

    private static bool IsApiRoute(string? pattern)
    {
        var path = (pattern ?? "").TrimStart('/');
        // Route matching ignores case, so a pattern mapped as /API is an /api endpoint too.
        return path.Equals("api", StringComparison.OrdinalIgnoreCase)
               || path.StartsWith("api/", StringComparison.OrdinalIgnoreCase);
    }
}
