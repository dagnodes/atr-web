namespace ATR.WebUI.Configure;

internal static class OpenApi
{
    /// <summary>
    /// The document is built from the endpoints; each operation's id is its <c>WithName</c>. The title is fixed and
    /// the <c>servers</c> list is removed, so the committed snapshot does not depend on the host that served it and the
    /// generated client calls the API relative to the page's origin.
    /// </summary>
    public static WebApplicationBuilder AddOpenApiDocument(this WebApplicationBuilder builder)
    {
        builder.Services.AddOpenApi(options => options.AddDocumentTransformer((document, _, _) =>
        {
            document.Info.Title = "ATR Web";
            document.Info.Version = "1";
            document.Servers = null;
            return Task.CompletedTask;
        }));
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
