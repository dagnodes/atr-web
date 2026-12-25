using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace ATR.Web.Platform.Configure;

public static class Json
{
    /// <summary>
    /// camelCase property names, nulls omitted, an enum as its member's name as declared, and numbers strict. OpenAPI
    /// reads the same options, so a lenient number setting would emit <c>integer|string</c> for every <c>int</c>.
    /// </summary>
    public static WebApplicationBuilder AddJson(this WebApplicationBuilder builder)
    {
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            var serializer = options.SerializerOptions;
            serializer.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            serializer.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
            serializer.NumberHandling = JsonNumberHandling.Strict;
            serializer.Converters.Add(new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false));
        });
        return builder;
    }
}
