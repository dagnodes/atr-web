using ATR.WebUI.ServiceModel.Types;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ATR.WebUI.ServiceInterface.Endpoints;

/// <summary>The envelope type an endpoint writes for success and for every error.</summary>
public sealed record EnvelopeMetadata(Type EnvelopeType);

public static class EndpointConventions
{
    private static readonly int[] ResponseStatusCodes =
    [
        StatusCodes.Status200OK,
        StatusCodes.Status400BadRequest,
        StatusCodes.Status404NotFound,
        StatusCodes.Status410Gone,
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
