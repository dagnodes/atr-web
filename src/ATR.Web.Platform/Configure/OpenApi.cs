using ATR.Web.Platform.Access;
using ATR.Web.Platform.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.OpenApi;

namespace ATR.Web.Platform.Configure;

public static class OpenApi
{
    private const string ApiKeyScheme = "ApiKey";
    private const string SessionScheme = "Session";

    /// <summary>
    /// The document is built from the endpoints; each operation's id is its <c>WithName</c>. The title is fixed and
    /// the <c>servers</c> list is removed, so the committed snapshot does not depend on the host that served it and the
    /// generated client calls the API relative to the page's origin. The document states the two credentials the
    /// access gate takes, either of which reads every operation, and that an endpoint the gate lets through
    /// without one needs neither.
    /// </summary>
    public static WebApplicationBuilder AddOpenApiDocument(this WebApplicationBuilder builder)
    {
        builder.Services.AddOpenApi(options =>
        {
            options.AddDocumentTransformer((document, _, _) =>
            {
                document.Info.Title = "ATR Web";
                document.Info.Version = "1";
                document.Servers = null;
                document.Components ??= new OpenApiComponents();
                RemoveNullFromEnums(document.Components);
                document.Components.SecuritySchemes = new Dictionary<string, IOpenApiSecurityScheme>
                {
                    [ApiKeyScheme] = new OpenApiSecurityScheme
                    {
                        Type = SecuritySchemeType.ApiKey,
                        In = ParameterLocation.Header,
                        Name = AccessGate.ApiKeyHeader,
                        Description = "An API key, as a script sends it on every request.",
                    },
                    [SessionScheme] = new OpenApiSecurityScheme
                    {
                        Type = SecuritySchemeType.ApiKey,
                        In = ParameterLocation.Cookie,
                        Name = AccessGate.SessionCookie,
                        Description = "The cookie CreateSession sets for a browser.",
                    },
                };
                document.Security =
                [
                    new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(ApiKeyScheme, document)] = [] },
                    new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(SessionScheme, document)] = [] },
                ];
                return Task.CompletedTask;
            });
            options.AddOperationTransformer((operation, context, _) =>
            {
                if (context.Description.ActionDescriptor.EndpointMetadata.OfType<AnonymousAccessMetadata>().Any())
                {
                    // An empty list overrides the document's requirement: no credential.
                    operation.Security = [];
                }

                return Task.CompletedTask;
            });
        });
        return builder;
    }

    /// <summary>.NET lists <c>null</c> among the members of an enum whose first use is optional. The property states that
    /// it is optional, so the enum's own schema has its members alone.</summary>
    private static void RemoveNullFromEnums(OpenApiComponents components)
    {
        foreach (var schema in (components.Schemas ?? new Dictionary<string, IOpenApiSchema>()).Values.OfType<OpenApiSchema>())
        {
            schema.Enum = schema.Enum?.Where(member => member is not null && !member.IsJsonNullSentinel()).ToList();
        }
    }

    /// <summary><c>GET /openapi/v1.json</c>, in Development alone; the committed snapshot is the contract.</summary>
    public static WebApplication MapOpenApiDocument(this WebApplication app)
    {
        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi();
        }

        return app;
    }
}
