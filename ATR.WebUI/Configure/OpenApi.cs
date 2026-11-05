namespace ATR.WebUI.Configure;

internal static class OpenApi
{
    /// <summary>The document is built from the endpoints; each operation's id is its <c>WithName</c>.</summary>
    public static WebApplicationBuilder AddOpenApiDocument(this WebApplicationBuilder builder)
    {
        builder.Services.AddOpenApi();
        return builder;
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
